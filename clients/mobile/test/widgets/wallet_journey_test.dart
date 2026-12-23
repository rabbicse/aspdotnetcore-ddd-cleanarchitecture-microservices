import 'dart:async';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/storage/key_value_store.dart';
import 'package:wallet_mobile/features/wallet/domain/wallet_models.dart';
import 'package:wallet_mobile/features/wallet/presentation/top_up_screen.dart';
import 'package:wallet_mobile/features/wallet/presentation/transfer_screen.dart';
import 'package:wallet_mobile/features/wallet/presentation/wallet_view.dart';
import 'package:wallet_mobile/features/wallet/presentation/withdraw_screen.dart';

import '../helpers/test_app.dart';

Map<String, Object?> _wallet({int balance = 500000}) => {
  'walletId': 'w1',
  'customerId': 'c1',
  'balance': balance,
  'availableBalance': balance,
  'currency': 'BDT',
  'version': 1,
};

Map<String, Object?> _transfer(
  int i, {
  String from = 'w1',
  String to = 'w2',
  String status = 'Completed',
  String? reason,
}) => {
  'transferId': 'tr$i',
  'fromWalletId': from,
  'toWalletId': to,
  'amount': 1000 + i,
  'currency': 'BDT',
  'status': status,
  'rejectionReason': reason,
  'createdOn': '2026-12-16T09:00:00Z',
};

Map<String, Object?> _ledgerEntry(int i) => {
  'entryId': 'e$i',
  'postingId': 'p$i',
  'kind': 'TopUp',
  'amount': 100 + i,
  'createdOn': '2026-12-16T09:00:00Z',
};

Map<String, Object?> _topUp(String status) => {
  'topUpId': 't9',
  'walletId': 'w1',
  'amount': 10000,
  'currency': 'BDT',
  'status': status,
};

const _overview = Scaffold(body: WalletOverviewView(walletId: 'w1'));

Finder get _list => find.byType(Scrollable).first;

void main() {
  testWidgets('balance: the available balance leads, then the balance and what is on hold', (tester) async {
    final handle = tester.ensureSemantics();
    final backend = FakeBackend(
      (request) async => switch (request.url.path) {
        '/api/wallets/w1' => json({..._wallet(), 'availableBalance': 400000}),
        '/api/wallets/w1/ledger' => json(<Object>[]),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, child: _overview);

    expect(tester.widget<Text>(find.byKey(const Key('availableBalance'))).data, '৳4,000.00');
    expect(tester.widget<Text>(find.byKey(const Key('balance'))).data, '৳5,000.00');
    final available = tester.getTopLeft(find.byKey(const Key('availableBalance')));
    final balance = tester.getTopLeft(find.byKey(const Key('balance')));
    expect(available.dy, lessThan(balance.dy), reason: 'what can be spent comes first');
    expect(
      tester.getSize(find.byKey(const Key('availableBalance'))).height,
      greaterThan(tester.getSize(find.byKey(const Key('balance'))).height),
    );
    expect(find.bySemanticsLabel('Available balance ৳4,000.00'), findsOneWidget);
    expect(find.bySemanticsLabel('Balance ৳5,000.00'), findsOneWidget);
    expect(find.bySemanticsLabel('On hold ৳1,000.00'), findsOneWidget);
    handle.dispose();
  });

  testWidgets('history: transfers sent and received, with status chips, paged with load more', (tester) async {
    var statusReads = 0;
    final backend = FakeBackend((request) async {
      final query = request.url.queryParameters;
      return switch (request.url.path) {
        '/api/wallets/w1' => json(_wallet()),
        '/api/wallets/w1/ledger' => json(<Object>[]),
        '/api/wallets/w1/transfers' when query['offset'] == '0' => json([
          _transfer(0, status: 'Screening'),
          _transfer(1, from: 'w3', to: 'w1'),
          _transfer(2, status: 'Rejected', reason: 'amount-over-limit'),
          for (var i = 3; i < 50; i++) _transfer(i),
        ]),
        // A new transfer arrived in between: the page starts with the last one already shown.
        '/api/wallets/w1/transfers' => json([_transfer(49), _transfer(50), _transfer(51)]),
        '/api/transfers/tr0' => json(_transfer(0, status: ++statusReads < 2 ? 'Screening' : 'Completed')),
        _ => notFound(),
      };
    });
    await pumpTestApp(tester, backend, child: _overview);

    expect(find.text('No activity yet. Top up to get started.'), findsOneWidget);
    await tapVisible(tester, find.text('Transfers'));
    await tester.pumpAndSettle();
    await _showHistory(tester);

    expect(find.text('Sent to w2'), findsWidgets);
    expect(find.text('Received from w3'), findsOneWidget);
    expect(find.text('-৳10.00'), findsOneWidget);
    expect(find.text('+৳10.01'), findsOneWidget);
    expect(find.text('Screening'), findsOneWidget);
    expect(find.text('Rejected'), findsOneWidget);
    expect(find.textContaining('Reason: amount-over-limit'), findsOneWidget);
    final first = backend.where('GET', '/api/wallets/w1/transfers').single.url.queryParameters;
    expect(first, {'limit': '50', 'offset': '0'});

    await tester.scrollUntilVisible(find.byKey(const Key('loadMore')), 500, scrollable: _list);
    await tapVisible(tester, find.byKey(const Key('loadMore')));
    await tester.pumpAndSettle();

    final pages = backend.where('GET', '/api/wallets/w1/transfers').toList();
    expect(pages, hasLength(2));
    expect(pages.last.url.queryParameters, {'limit': '50', 'offset': '50'});
    // The duplicate is dropped (two tiles with one key would not even build); a short page is the last.
    await tester.scrollUntilVisible(find.byKey(const Key('transfer-tr51')), 500, scrollable: _list);
    expect(find.byKey(const Key('transfer-tr49')), findsOneWidget);
    expect(find.byKey(const Key('loadMore')), findsNothing);

    // An in-progress transfer opens its status screen.
    await tester.scrollUntilVisible(find.byKey(const Key('transfer-tr0')), -500, scrollable: _list);
    // The board rows are taller than a list tile: scrolling back stops with the row half above the view.
    await tester.ensureVisible(find.byKey(const Key('transfer-tr0')));
    await tester.pumpAndSettle();
    await tapVisible(tester, find.byKey(const Key('transfer-tr0')));
    await pumpUntilFound(tester, find.text('Transfer completed'));
    await tapVisible(tester, find.widgetWithText(FilledButton, 'Done'));
    await tester.pumpAndSettle();
    // Back on the wallet, the history was re-read from the newest.
    expect(backend.where('GET', '/api/wallets/w1/transfers').last.url.queryParameters['offset'], '0');
  });

  testWidgets('history: the ledger has no offset, so load more asks for a larger limit', (tester) async {
    final backend = FakeBackend((request) async {
      final limit = int.parse(request.url.queryParameters['limit'] ?? '50');
      return switch (request.url.path) {
        '/api/wallets/w1' => json(_wallet()),
        '/api/wallets/w1/ledger' => json([for (var i = 0; i < (limit < 60 ? limit : 60); i++) _ledgerEntry(i)]),
        _ => notFound(),
      };
    });
    await pumpTestApp(tester, backend, child: _overview);

    await tester.scrollUntilVisible(find.byKey(const Key('loadMore')), 500, scrollable: _list);
    await tapVisible(tester, find.byKey(const Key('loadMore')));
    await tester.pumpAndSettle();

    final reads = backend.where('GET', '/api/wallets/w1/ledger').map((r) => r.url.queryParameters).toList();
    expect(reads, [
      {'limit': '50'},
      {'limit': '100'},
    ]);
    await tester.scrollUntilVisible(find.text('+৳1.59'), 500, scrollable: _list);
    expect(find.byKey(const Key('loadMore')), findsNothing);
  });

  testWidgets('history: withdrawals with their status, and an empty list explained', (tester) async {
    var withdrawals = <Object>[];
    final backend = FakeBackend(
      (request) async => switch (request.url.path) {
        '/api/wallets/w1' => json(_wallet()),
        '/api/wallets/w1/ledger' => json(<Object>[]),
        '/api/wallets/w1/withdrawals' => json(withdrawals),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, child: _overview);
    await tapVisible(tester, find.text('Withdrawals'));
    await tester.pumpAndSettle();
    expect(find.text('No withdrawals yet.'), findsOneWidget);

    withdrawals = [
      {'withdrawalId': 'wd1', 'walletId': 'w1', 'amount': 5000, 'status': 'PayoutPending'},
      {'withdrawalId': 'wd2', 'walletId': 'w1', 'amount': 7000, 'status': 'Failed', 'failureReason': 'bank-declined'},
    ];
    // Back to the top first (the tabs were scrolled into view), then pull to refresh.
    await tester.drag(_list, const Offset(0, 3000));
    await tester.pumpAndSettle();
    await tester.fling(_list, const Offset(0, 400), 1000);
    await tester.pumpAndSettle();
    await _showHistory(tester);

    expect(find.text('Payout pending'), findsOneWidget);
    expect(find.text('Failed'), findsOneWidget);
    expect(find.textContaining('Reason: bank-declined'), findsOneWidget);
    expect(find.text('-৳50.00'), findsOneWidget);
  });

  testWidgets('top-up: still pending after the wait, it is kept on the device to follow', (tester) async {
    var now = DateTime.utc(2026, 12, 18);
    final store = InMemoryKeyValueStore();
    final backend = FakeBackend(
      (request) async => request.method == 'POST'
          ? json({'topUpId': 't1', 'status': 'Pending'}, 202)
          : json({'topUpId': 't1', 'walletId': 'w1', 'amount': 10000, 'status': 'Pending'}),
    );
    await pumpTestApp(
      tester,
      backend,
      store: store,
      clock: () => now = now.add(const Duration(seconds: 10)),
      child: const TopUpScreen(walletId: 'w1'),
    );

    await tester.enterText(find.byKey(const Key('amount')), '100');
    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();

    expect(find.textContaining('Still processing'), findsOneWidget);
    expect(backend.where('GET', '/api/top-ups/t1').length, greaterThan(1));
    expect(jsonDecode(store.values[StoreKeys.pendingTopUps('w1')]!), ['t1']);
  });

  testWidgets('top-up: the wallet shows a pending one as processing and checks it again', (tester) async {
    var topUpReads = 0;
    final store = InMemoryKeyValueStore({StoreKeys.pendingTopUps('w1'): '["t9"]'});
    final backend = FakeBackend(
      (request) async => switch (request.url.path) {
        '/api/wallets/w1' => json(_wallet(balance: topUpReads < 2 ? 500000 : 510000)),
        '/api/wallets/w1/ledger' => json(<Object>[]),
        '/api/top-ups/t9' => json(_topUp(++topUpReads < 2 ? 'Pending' : 'Completed')),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, store: store, child: _overview);

    expect(find.text('Top-up ৳100.00'), findsOneWidget);
    expect(find.text('Processing'), findsOneWidget);

    await tapVisible(tester, find.byKey(const Key('checkTopUp-t9')));
    await tester.pumpAndSettle();

    expect(find.text('Completed'), findsOneWidget);
    expect(tester.widget<Text>(find.byKey(const Key('balance'))).data, '৳5,100.00');
    expect(store.values.containsKey(StoreKeys.pendingTopUps('w1')), isFalse);
  });

  testWidgets('top-up: tapping a processing one follows it to the end', (tester) async {
    var topUpReads = 0;
    final store = InMemoryKeyValueStore({StoreKeys.pendingTopUps('w1'): '["t9"]'});
    final backend = FakeBackend(
      (request) async => switch (request.url.path) {
        '/api/wallets/w1' => json(_wallet()),
        '/api/wallets/w1/ledger' => json(<Object>[]),
        '/api/top-ups/t9' => json(
          _topUp(++topUpReads < 3 ? 'Pending' : 'Declined')..['declineReason'] = 'card-declined',
        ),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, store: store, child: _overview);

    await tapVisible(tester, find.byKey(const Key('topUp-t9')));
    await pumpUntilFound(tester, find.text('Card declined'));
    expect(find.textContaining('card-declined'), findsOneWidget);
    expect(store.values.containsKey(StoreKeys.pendingTopUps('w1')), isFalse);
  });

  testWidgets('a top-up the server no longer knows is forgotten', (tester) async {
    final store = InMemoryKeyValueStore({StoreKeys.pendingTopUps('w1'): '["gone"]'});
    final backend = FakeBackend(
      (request) async => switch (request.url.path) {
        '/api/wallets/w1' => json(_wallet()),
        '/api/wallets/w1/ledger' => json(<Object>[]),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, store: store, child: _overview);

    expect(find.text('Top-ups'), findsNothing);
    expect(store.values, isEmpty);
  });

  testWidgets('transfer over the limit: the confirmation warns, and cancelling sends nothing', (tester) async {
    final backend = FakeBackend((request) async => json(_wallet()..['walletId'] = 'w2'));
    final rich = Wallet.fromJson(_wallet(balance: 10000000));
    await pumpTestApp(tester, backend, child: TransferScreen(fromWallet: rich));

    await tester.enterText(find.byKey(const Key('recipient')), 'c2');
    await tester.enterText(find.byKey(const Key('amount')), '60000');
    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();

    expect(find.text('Send ৳60,000.00?'), findsOneWidget);
    expect(find.byKey(const Key('confirmWarning')), findsOneWidget);
    await tapVisible(tester, find.byKey(const Key('cancel')));
    await tester.pumpAndSettle();

    expect(find.text('Send ৳60,000.00?'), findsNothing);
    expect(backend.where('POST', '/api/transfers'), isEmpty);
    expect(find.text('Send'), findsOneWidget);
  });

  testWidgets('withdrawal: cancelling the confirmation sends nothing', (tester) async {
    final backend = FakeBackend((_) async => notFound());
    await pumpTestApp(tester, backend, child: WithdrawScreen(wallet: Wallet.fromJson(_wallet())));

    await tester.enterText(find.byKey(const Key('bankRef')), 'OK-123');
    await tester.enterText(find.byKey(const Key('amount')), '10');
    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();
    expect(find.text('Withdraw ৳10.00?'), findsOneWidget);
    await tapVisible(tester, find.byKey(const Key('cancel')));
    await tester.pumpAndSettle();

    expect(backend.requests, isEmpty);
  });
}

/// The wallet's header (balance, live line, actions) fills most of the 800x600 test view, so the history rows start
/// below it; bring the history's tabs to the top before looking for rows.
Future<void> _showHistory(WidgetTester tester) async {
  final context = tester.element(find.byKey(const Key('historyTabs')));
  unawaited(Scrollable.ensureVisible(context, alignment: 0));
  await tester.pumpAndSettle();
}
