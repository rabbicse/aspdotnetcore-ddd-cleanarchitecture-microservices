import 'package:flutter/foundation.dart';

import '../saga/saga.dart';

/// What the developer panel shows: every HTTP call the app makes and every realtime push it receives, newest first,
/// kept in memory only (never stored, never sent anywhere).
///
/// Nothing secret goes in: request and response bodies are not recorded, headers only from an allow list
/// (`Idempotency-Key`, `X-Correlation-Id`, `traceparent`), and query parameters that could carry a secret (tokens,
/// passwords, codes) are replaced with `[redacted]`. The `Authorization` header is recorded only as present or not.
class DevJournal extends ChangeNotifier {
  DevJournal({this.capacity = 300, DateTime Function()? clock}) : _clock = clock ?? DateTime.now;

  final int capacity;
  final DateTime Function() _clock;
  final _entries = <JournalEntry>[];
  var _seq = 0;
  var _disposed = false;

  /// Newest first.
  List<JournalEntry> get entries => List.unmodifiable(_entries);

  /// Records one HTTP exchange. [requestHeaders] and [responseHeaders] are filtered here; pass them as they are.
  void recordHttp({
    required String method,
    required Uri uri,
    required Map<String, String> requestHeaders,
    Map<String, String> responseHeaders = const {},
    int? status,
    required Duration elapsed,
    String? error,
  }) {
    final request = _lower(requestHeaders);
    final response = _lower(responseHeaders);
    String? header(String name) => request[name] ?? response[name];
    _add(
      JournalEntry._(
        seq: ++_seq,
        at: _clock(),
        kind: JournalKind.http,
        line: lineOfPath(uri.path),
        method: method.toUpperCase(),
        target: redactTarget(uri),
        status: status,
        elapsedMs: elapsed.inMilliseconds,
        error: error,
        idempotencyKey: header('idempotency-key'),
        correlationId: header('x-correlation-id'),
        traceparent: header('traceparent'),
        replayed: response['idempotency-replayed']?.toLowerCase() == 'true',
        authorized: request.containsKey('authorization'),
      ),
    );
  }

  /// Records a realtime push: its event type, status and ids (the pushes carry no names or amounts).
  void recordPush({required String type, String? status, Map<String, String?> ids = const {}, TransitLine? line}) {
    _add(
      JournalEntry._(
        seq: ++_seq,
        at: _clock(),
        kind: JournalKind.realtime,
        line: line ?? lineOfEvent(type),
        method: 'PUSH',
        target: type,
        status: null,
        detail: [
          if (status != null) 'status $status',
          for (final MapEntry(:key, :value) in ids.entries)
            if (value != null) '$key $value',
        ].join(' · '),
      ),
    );
  }

  /// Records a change of the realtime connection (connected, dropped, retrying).
  void recordSocket(String note, {Uri? uri}) {
    _add(
      JournalEntry._(
        seq: ++_seq,
        at: _clock(),
        kind: JournalKind.realtime,
        method: 'WS',
        target: uri == null ? note : redactTarget(uri),
        detail: uri == null ? null : note,
      ),
    );
  }

  void clear() {
    _entries.clear();
    _notify();
  }

  void _add(JournalEntry entry) {
    if (_disposed) return;
    _entries.insert(0, entry);
    if (_entries.length > capacity) _entries.removeRange(capacity, _entries.length);
    _notify();
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    super.dispose();
  }

  static Map<String, String> _lower(Map<String, String> headers) => {
    for (final MapEntry(:key, :value) in headers.entries) key.toLowerCase(): value,
  };
}

enum JournalKind { http, realtime }

class JournalEntry {
  const JournalEntry._({
    required this.seq,
    required this.at,
    required this.kind,
    required this.method,
    required this.target,
    this.line,
    this.status,
    this.elapsedMs,
    this.error,
    this.idempotencyKey,
    this.correlationId,
    this.traceparent,
    this.replayed = false,
    this.authorized = false,
    this.detail,
  });

  final int seq;
  final DateTime at;
  final JournalKind kind;

  /// The line it belongs to, for its colour tag; `null` for calls outside the four lines (wallet reads, sign-in).
  final TransitLine? line;

  /// `GET`, `POST`, ... for HTTP; `PUSH` or `WS` for realtime.
  final String method;

  /// The path with its (redacted) query, or the event type.
  final String target;
  final int? status;
  final int? elapsedMs;

  /// Why there was no HTTP answer (timeout, refused connection).
  final String? error;
  final String? idempotencyKey;
  final String? correlationId;
  final String? traceparent;

  /// The server answered `Idempotency-Replayed: true`.
  final bool replayed;

  /// A bearer token was sent (its value is never recorded).
  final bool authorized;
  final String? detail;

  bool get failed => error != null || (status != null && status! >= 400);
}

const _secretWords = ['token', 'password', 'secret', 'code', 'key', 'otp', 'signature', 'credential'];

/// Whether a query parameter or header name could carry a secret.
bool isSensitiveName(String name) {
  final lower = name.toLowerCase();
  return _secretWords.any(lower.contains) || lower == 'authorization' || lower == 'cookie';
}

/// The path and query of [uri], with every sensitive query value replaced by `[redacted]`. Scheme, host and any
/// user info are dropped.
String redactTarget(Uri uri) {
  if (uri.query.isEmpty) return uri.path.isEmpty ? '/' : uri.path;
  final params = uri.queryParametersAll;
  final query = [
    for (final MapEntry(:key, :value) in params.entries)
      for (final v in value.isEmpty ? [''] : value) '$key=${isSensitiveName(key) ? '[redacted]' : v}',
  ].join('&');
  return '${uri.path.isEmpty ? '/' : uri.path}?$query';
}

/// The line an API path belongs to.
TransitLine? lineOfPath(String path) {
  final p = path.toLowerCase();
  if (p.contains('/top-ups')) return TransitLine.moneyIn;
  if (p.contains('/transfers')) return TransitLine.transfer;
  if (p.contains('/withdrawals')) return TransitLine.withdrawal;
  if (p.contains('/customers')) return TransitLine.identity;
  return null;
}

/// The line a realtime event belongs to (`wallet.topped-up`, `wallet.transfer-completed`, `kyc.customer-verified`).
TransitLine? lineOfEvent(String type) {
  final t = type.toLowerCase();
  if (t.contains('top')) return TransitLine.moneyIn;
  if (t.contains('transfer')) return TransitLine.transfer;
  if (t.contains('withdraw') || t.contains('payout')) return TransitLine.withdrawal;
  if (t.startsWith('kyc') || t.contains('customer')) return TransitLine.identity;
  return null;
}
