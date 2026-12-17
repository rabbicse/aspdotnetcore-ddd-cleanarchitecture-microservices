import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/features/realtime/data/realtime_client.dart';
import 'package:wallet_mobile/features/realtime/domain/realtime_push.dart';

const wallet = '1a2b3c4d-0000-4000-8000-00000000000a';

class FakeSocket implements RealtimeSocket {
  FakeSocket(this.uri, this.protocols);

  final Uri uri;
  final List<String> protocols;
  final frames = StreamController<Object?>();
  bool closed = false;

  @override
  Future<void> get ready async {}

  @override
  Stream<Object?> get stream => frames.stream;

  @override
  Future<void> close() async {
    closed = true;
    await frames.close();
  }
}

class FixedToken implements AccessTokenSource {
  const FixedToken(this.token);

  final String token;

  @override
  Future<String?> accessToken() async => token;

  @override
  Future<bool> refresh() async => false;
}

void main() {
  test('is off without a URL', () async {
    final client = RealtimeClient(url: null, tokens: const NoAccessToken(), signedIn: false);
    expect(client.enabled, isFalse);
    expect(await client.pushes(walletId: wallet).toList(), isEmpty);
  });

  test('filters by wallet without login, yields what concerns it and reconnects when the socket drops', () async {
    final sockets = <FakeSocket>[];
    final client = RealtimeClient(
      url: Uri.parse('ws://rt.test/ws'),
      tokens: const NoAccessToken(),
      signedIn: false,
      connect: (uri, protocols) {
        final socket = FakeSocket(uri, protocols);
        sockets.add(socket);
        return socket;
      },
      backoff: (_) => Duration.zero,
    );

    final received = <RealtimePush>[];
    final subscription = client.pushes(walletId: wallet).listen(received.add);
    await pumpEventQueue();
    expect(sockets, hasLength(1));
    expect(sockets.single.uri.toString(), 'ws://rt.test/ws?walletId=$wallet');
    expect(sockets.single.protocols, ['realtime.v1']);

    sockets.single.frames
      ..add('{"type":"hello","scope":"filtered"}')
      ..add('{"type":"wallet.opened","walletId":"other"}')
      ..add('{"type":"wallet.topped-up","walletId":"$wallet","status":"Completed"}')
      ..add('not json');
    await pumpEventQueue();
    expect(received.map((p) => p.type), ['hello', 'wallet.topped-up']);

    await sockets.first.frames.close(); // the server went away
    await pumpEventQueue();
    expect(sockets, hasLength(2));

    await subscription.cancel();
    expect(sockets.last.closed, isTrue);
  });

  test('signed in, sends the token as a subprotocol and no filters', () async {
    FakeSocket? socket;
    final client = RealtimeClient(
      url: Uri.parse('ws://rt.test/ws'),
      tokens: const FixedToken('a.b.c'),
      signedIn: true,
      connect: (uri, protocols) => socket = FakeSocket(uri, protocols),
    );
    final subscription = client.pushes(walletId: wallet).listen((_) {});
    await pumpEventQueue();
    expect(socket!.uri.toString(), 'ws://rt.test/ws');
    expect(socket!.protocols, ['realtime.v1', 'access_token.a.b.c']);
    await subscription.cancel();
  });

  test('push parsing and matching', () {
    expect(RealtimePush.tryParse(42), isNull);
    expect(RealtimePush.tryParse('{"walletId":"x"}'), isNull);
    final transfer = RealtimePush.tryParse(
      '{"type":"wallet.transfer-completed","recipientWalletId":"${wallet.toUpperCase()}"}',
    )!;
    expect(transfer.concerns(walletId: wallet), isTrue);
    expect(transfer.concerns(walletId: 'other'), isFalse);
  });

  test('backoff grows to 30 s', () {
    expect(reconnectDelay(0).inMilliseconds, inInclusiveRange(500, 1000));
    expect(reconnectDelay(10).inMilliseconds, inInclusiveRange(15000, 30000));
  });
}
