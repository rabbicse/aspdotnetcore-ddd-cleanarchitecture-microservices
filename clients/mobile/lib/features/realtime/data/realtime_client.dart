import 'dart:async';
import 'dart:math';

import 'package:web_socket_channel/web_socket_channel.dart';

import '../../../core/dev/dev_journal.dart';
import '../../../core/http/api_client.dart';
import '../../../core/saga/saga.dart';
import '../domain/realtime_push.dart';

/// The subprotocol the Realtime service selects; the token, if any, rides in a second one (`access_token.<jwt>`),
/// the same way the browser sends it.
const realtimeSubprotocol = 'realtime.v1';

/// An open WebSocket, as far as the client needs one (a seam for tests).
abstract interface class RealtimeSocket {
  /// Completes when the handshake succeeded; fails when it did not.
  Future<void> get ready;

  /// The text frames; done when the socket closes.
  Stream<Object?> get stream;

  Future<void> close();
}

typedef RealtimeConnector = RealtimeSocket Function(Uri uri, List<String> protocols);

/// Live updates from the Realtime service: connects, yields the pushes that concern a wallet or customer, and
/// reconnects with backoff (1 s doubling to 30 s, with jitter) when the socket drops, for example when the access
/// token expires and the server closes it; the next attempt asks [AccessTokenSource] for a fresh one. With a
/// [DevJournal], connections and pushes are recorded for the developer panel (the token never is).
class RealtimeClient {
  RealtimeClient({
    required this._url,
    required this._tokens,
    required this._signedIn,
    RealtimeConnector? connect,
    Duration Function(int attempt)? backoff,
    this._journal,
  }) : _connect = connect ?? _channelConnector,
       _backoff = backoff ?? reconnectDelay;

  final Uri? _url;
  final AccessTokenSource _tokens;
  final bool _signedIn;
  final RealtimeConnector _connect;
  final Duration Function(int attempt) _backoff;
  final DevJournal? _journal;

  bool get enabled => _url != null;

  /// The pushes about [walletId] or [customerId], for as long as the stream is listened to. Empty when live updates
  /// are off. Signed in, the server picks the user's own events from the token; without login (auth off) the ids are
  /// sent as filters.
  Stream<RealtimePush> pushes({String? walletId, String? customerId}) {
    final base = _url;
    if (base == null) return const Stream.empty();

    late final StreamController<RealtimePush> controller;
    var stopped = false;
    var attempt = 0;
    RealtimeSocket? socket;
    Timer? timer;

    void schedule(Future<void> Function() connect) {
      if (stopped) return;
      timer = Timer(_backoff(attempt++), () => unawaited(connect()));
    }

    Future<void> connect() async {
      if (stopped) return;
      String? token;
      try {
        token = _signedIn ? await _tokens.accessToken() : null;
      } on Object {
        token = null;
      }
      if (stopped) return;
      if (_signedIn && token == null) {
        schedule(connect); // signed out or offline: try again later
        return;
      }

      final uri = socketUri(base, walletId: walletId, customerId: customerId, signedIn: _signedIn);
      final current = socket = _connect(uri, socketProtocols(token));
      try {
        await current.ready;
      } on Object {
        socket = null;
        _journal?.recordSocket('could not connect, retrying', uri: uri);
        schedule(connect);
        return;
      }
      if (stopped) {
        await current.close();
        return;
      }
      _journal?.recordSocket('connected', uri: uri);
      current.stream.listen(
        (data) {
          final push = RealtimePush.tryParse(data);
          if (push == null || !push.concerns(walletId: walletId, customerId: customerId)) return;
          if (push.isHello) attempt = 0;
          _record(push, walletId);
          controller.add(push);
        },
        onError: (Object _) {},
        onDone: () {
          if (socket == current) socket = null;
          if (!stopped) _journal?.recordSocket('closed, reconnecting', uri: uri);
          schedule(connect);
        },
      );
    }

    controller = StreamController<RealtimePush>(
      onListen: () => unawaited(connect()),
      onCancel: () async {
        stopped = true;
        timer?.cancel();
        await socket?.close();
      },
    );
    return controller.stream;
  }

  void _record(RealtimePush push, String? walletId) {
    final journal = _journal;
    if (journal == null) return;
    final received = walletId != null && push.recipientWalletId?.toLowerCase() == walletId.toLowerCase();
    journal.recordPush(
      type: push.type,
      status: push.status,
      line: received ? TransitLine.moneyIn : null,
      ids: {
        'customer': push.customerId,
        'wallet': push.walletId,
        'transfer': push.transferId,
        'withdrawal': push.withdrawalId,
        'from': push.senderWalletId,
        'to': push.recipientWalletId,
      },
    );
  }
}

/// The socket URL; without login, the wallet and customer go along as filters.
Uri socketUri(Uri base, {String? walletId, String? customerId, required bool signedIn}) {
  if (signedIn) return base;
  final query = {...base.queryParameters, 'walletId': ?walletId, 'customerId': ?customerId};
  return base.replace(queryParameters: query.isEmpty ? null : query);
}

List<String> socketProtocols(String? token) =>
    token == null ? const [realtimeSubprotocol] : [realtimeSubprotocol, 'access_token.$token'];

final _random = Random();

/// 1 s doubling to 30 s, with up to 50 % jitter so many devices do not reconnect in step.
Duration reconnectDelay(int attempt) {
  final base = min(30000, 1000 * pow(2, min(attempt, 15)).toInt());
  return Duration(milliseconds: (base * (0.5 + _random.nextDouble() * 0.5)).round());
}

RealtimeSocket _channelConnector(Uri uri, List<String> protocols) =>
    _ChannelSocket(WebSocketChannel.connect(uri, protocols: protocols));

class _ChannelSocket implements RealtimeSocket {
  _ChannelSocket(this._channel);

  final WebSocketChannel _channel;

  @override
  Future<void> get ready => _channel.ready;

  @override
  Stream<Object?> get stream => _channel.stream;

  @override
  Future<void> close() async => _channel.sink.close();
}
