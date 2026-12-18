import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/app/developer_panel.dart';
import 'package:wallet_mobile/app/providers.dart';
import 'package:wallet_mobile/core/dev/dev_journal.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/core/saga/saga.dart';
import 'package:wallet_mobile/features/realtime/data/realtime_client.dart';

import '../helpers/test_app.dart';

class _Tokens implements AccessTokenSource {
  @override
  Future<String?> accessToken() async => 'secret-access-token';

  @override
  Future<bool> refresh() async => false;
}

void main() {
  group('redaction', () {
    test('query values that could carry a secret are replaced; the rest stays', () {
      final uri = Uri.parse(
        'http://storage.test:9000/kyc-documents/c1/d1?X-Amz-Algorithm=AWS4&X-Amz-Credential=AKIA%2F1'
        '&X-Amz-Signature=abc123&access_token=jwt&limit=50',
      );
      final target = redactTarget(uri);
      expect(target, startsWith('/kyc-documents/c1/d1?'));
      expect(target, contains('X-Amz-Algorithm=AWS4'));
      expect(target, contains('limit=50'));
      expect(target, contains('X-Amz-Credential=[redacted]'));
      expect(target, contains('X-Amz-Signature=[redacted]'));
      expect(target, contains('access_token=[redacted]'));
      for (final secret in ['AKIA', 'abc123', 'jwt']) {
        expect(target, isNot(contains(secret)));
      }
      expect(target, isNot(contains('storage.test')), reason: 'host and scheme are dropped');
    });

    test('names that could carry a secret', () {
      for (final name in ['Authorization', 'access_token', 'refresh_token', 'password', 'mfa_code', 'Cookie']) {
        expect(isSensitiveName(name), isTrue, reason: name);
      }
      for (final name in ['limit', 'offset', 'customerId', 'to']) {
        expect(isSensitiveName(name), isFalse, reason: name);
      }
    });
  });

  test('ApiClient records method, path, status, key and correlation id; never the token or the body', () async {
    final journal = DevJournal();
    final client = ApiClient(
      baseUrl: Uri.parse('http://gateway.test/wallet'),
      tokens: _Tokens(),
      journal: journal,
      httpClient: MockClient(
        (request) async => http.Response(
          '{"transferId":"tr1"}',
          202,
          headers: {'x-correlation-id': 'corr-1', 'idempotency-replayed': 'true'},
        ),
      ),
    );

    await client.post(
      '/api/transfers',
      body: {'fromWalletId': 'w1', 'toWalletId': 'w2', 'amount': 2500, 'password': 'p4ss'},
      headers: {'Idempotency-Key': 'key-1'},
    );

    final entry = journal.entries.single;
    expect(entry.method, 'POST');
    expect(entry.target, '/wallet/api/transfers');
    expect(entry.status, 202);
    expect(entry.line, TransitLine.transfer);
    expect(entry.idempotencyKey, 'key-1');
    expect(entry.correlationId, 'corr-1');
    expect(entry.replayed, isTrue);
    expect(entry.authorized, isTrue);
    expect(entry.elapsedMs, isNotNull);
    final everything = [entry.method, entry.target, entry.detail, entry.idempotencyKey, entry.correlationId].join(' ');
    expect(everything, isNot(contains('secret-access-token')));
    expect(everything, isNot(contains('p4ss')));
  });

  test('a call without an answer is recorded as failed', () async {
    final journal = DevJournal();
    final client = ApiClient(
      baseUrl: Uri.parse('http://gateway.test'),
      journal: journal,
      httpClient: MockClient((_) async => throw http.ClientException('refused')),
    );
    await expectLater(client.get('/kyc/api/customers/c1'), throwsA(anything));
    final entry = journal.entries.single;
    expect(entry.error, 'no connection');
    expect(entry.failed, isTrue);
    expect(entry.line, TransitLine.identity);
  });

  test('newest first, capped, cleared on demand', () {
    final journal = DevJournal(capacity: 3);
    var notified = 0;
    journal.addListener(() => notified++);
    for (var i = 0; i < 5; i++) {
      journal.recordHttp(
        method: 'GET',
        uri: Uri.parse('http://x.test/api/wallets/w$i'),
        requestHeaders: const {},
        status: 200,
        elapsed: Duration.zero,
      );
    }
    expect(journal.entries.map((e) => e.target), ['/api/wallets/w4', '/api/wallets/w3', '/api/wallets/w2']);
    journal.clear();
    expect(journal.entries, isEmpty);
    expect(notified, 6);
  });

  test('realtime pushes are recorded with their line; the token never is', () async {
    final journal = DevJournal();
    final client = RealtimeClient(
      url: Uri.parse('ws://rt.test/ws'),
      tokens: const _FixedToken('jwt-secret'),
      signedIn: true,
      journal: journal,
      connect: (uri, protocols) => _Socket([
        '{"type":"hello"}',
        '{"type":"wallet.transfer-completed","status":"Completed","senderWalletId":"w9","recipientWalletId":"w1",'
            '"transferId":"tr1"}',
        '{"type":"wallet.withdrawal-failed","walletId":"w1","withdrawalId":"wd1","status":"Failed"}',
      ]),
    );
    final pushes = await client.pushes(walletId: 'w1').take(3).toList();
    expect(pushes.map((p) => p.type), ['hello', 'wallet.transfer-completed', 'wallet.withdrawal-failed']);

    final recorded = journal.entries.where((e) => e.method == 'PUSH').toList();
    expect(recorded.map((e) => e.target), ['wallet.withdrawal-failed', 'wallet.transfer-completed', 'hello']);
    expect(recorded[0].line, TransitLine.withdrawal);
    expect(recorded[1].line, TransitLine.moneyIn, reason: 'received by this wallet');
    expect(recorded[1].detail, contains('transfer tr1'));
    expect(journal.entries.any((e) => e.method == 'WS' && e.detail == 'connected'), isTrue);
    for (final e in journal.entries) {
      expect('${e.target} ${e.detail}', isNot(contains('jwt-secret')));
    }
  });

  testWidgets('the developer panel lists the journal with accessible rows and clears it', (tester) async {
    final backend = FakeBackend((_) async => notFound());
    await pumpTestApp(
      tester,
      backend,
      child: const Scaffold(body: Center(child: DeveloperButton())),
    );
    final container = ProviderScope.containerOf(tester.element(find.byType(DeveloperButton)));
    final journal = container.read(devJournalProvider);
    journal
      ..recordHttp(
        method: 'POST',
        uri: Uri.parse('http://gateway.test/wallet/api/withdrawals'),
        requestHeaders: const {'Idempotency-Key': 'k-42', 'Authorization': 'Bearer jwt-secret'},
        status: 202,
        elapsed: const Duration(milliseconds: 85),
      )
      ..recordPush(type: 'wallet.withdrawal-failed', status: 'Failed');

    await tester.tap(find.byKey(const Key('developerPanel')));
    await tester.pumpAndSettle();

    expect(find.text('Developer'), findsOneWidget);
    expect(find.text('/wallet/api/withdrawals'), findsOneWidget);
    expect(find.textContaining('k-42'), findsOneWidget);
    expect(find.textContaining('jwt-secret'), findsNothing);
    expect(
      find.bySemanticsLabel(RegExp(r'^POST /wallet/api/withdrawals, status 202, 85 milliseconds')),
      findsOneWidget,
    );

    await tester.tap(find.byKey(const Key('clearJournal')));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('journalEmpty')), findsOneWidget);
  });
}

class _FixedToken implements AccessTokenSource {
  const _FixedToken(this.token);

  final String token;

  @override
  Future<String?> accessToken() async => token;

  @override
  Future<bool> refresh() async => false;
}

class _Socket implements RealtimeSocket {
  _Socket(this.frames);

  final List<String> frames;

  @override
  Future<void> get ready async {}

  @override
  Stream<Object?> get stream => Stream.fromIterable(frames);

  @override
  Future<void> close() async {}
}
