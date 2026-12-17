import 'package:uuid/uuid.dart';

import '../http/api_exception.dart';

/// Hands out `Idempotency-Key` values for one form (top-up, transfer, withdrawal).
///
/// A key belongs to one attempt: the user's intent to send one particular request. Retrying the same request
/// (after a timeout, a dropped connection or a 5xx) reuses the key, so the server runs it at most once. Changing the
/// request, or getting a definitive answer, starts a new attempt with a fresh key; reusing a key for a different body
/// is a `422`.
class IdempotencyKeys {
  IdempotencyKeys({String Function()? newKey}) : _newKey = newKey ?? const Uuid().v4;

  final String Function() _newKey;
  String? _key;
  Object? _request;

  /// The key for [request]: the current one when the request is unchanged, otherwise a new one.
  ///
  /// [request] must have value equality (a record, a string, a number).
  String keyFor(Object request) {
    if (_key == null || _request != request) {
      _key = _newKey();
      _request = request;
    }
    return _key!;
  }

  /// Forget the key: the next request is a new attempt.
  void complete() {
    _key = null;
    _request = null;
  }

  /// Sends [request] through [call] with its key.
  ///
  /// The key is kept when the outcome is unknown (no answer, or a 5xx), so retrying the same request is safe. It is
  /// dropped after a success or a 4xx, which retrying cannot change.
  Future<T> run<T>(Object request, Future<T> Function(String key) call) async {
    final key = keyFor(request);
    try {
      final result = await call(key);
      complete();
      return result;
    } on ApiException catch (e) {
      if (e.statusCode < 500) complete();
      rethrow;
    }
  }
}
