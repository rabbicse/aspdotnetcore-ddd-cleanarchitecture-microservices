import 'dart:convert';

/// A non-success HTTP answer, read from an RFC 9457 problem document (KYC, Wallet) or a Chabi error envelope.
class ApiException implements Exception {
  const ApiException(
    this.statusCode, {
    this.title,
    this.detail,
    this.code,
    this.fieldErrors = const {},
    this.details = const {},
  });

  /// Builds the exception from a response body; tolerates empty or non-JSON bodies.
  factory ApiException.fromResponse(int statusCode, String body) {
    Object? json;
    try {
      json = body.isEmpty ? null : jsonDecode(body);
    } on FormatException {
      json = null;
    }
    if (json is! Map<String, dynamic>) return ApiException(statusCode);

    // Chabi: {"error": {"code", "message", "details"}, "meta": {...}}
    final error = json['error'];
    if (error is Map<String, dynamic>) {
      final code = error['code'] as String?;
      final details = error['details'];
      return ApiException(
        statusCode,
        code: code,
        detail: error['message'] as String?,
        // Only a validation failure names fields in `details`; elsewhere they carry data (the `mfa_token` of
        // `mfa_required`, `retry_after_seconds` of a lock), which must never be shown as a message.
        fieldErrors: code == null || code == 'validation_failed' ? _fieldErrors(details) : const {},
        details: details is Map ? {for (final e in details.entries) e.key.toString(): e.value.toString()} : const {},
      );
    }

    // RFC 9457: {"type", "title", "status", "detail", "errors": {"Field": ["message"]}}
    return ApiException(
      statusCode,
      title: json['title'] as String?,
      detail: json['detail'] as String?,
      fieldErrors: _fieldErrors(json['errors']),
    );
  }

  final int statusCode;
  final String? title;
  final String? detail;

  /// A machine-readable error code (Chabi's `error.code`), when the server sends one.
  final String? code;

  /// Validation messages by field name.
  final Map<String, List<String>> fieldErrors;

  /// Chabi's `error.details` as sent (string values), e.g. the `mfa_token` of `mfa_required`. May hold secrets:
  /// never log or show it.
  final Map<String, String> details;

  bool get isNotFound => statusCode == 404;
  bool get isConflict => statusCode == 409;
  bool get isUnauthorized => statusCode == 401;

  /// A message fit to show the user.
  String get message {
    if (fieldErrors.isNotEmpty) return fieldErrors.values.expand((m) => m).join('\n');
    return detail ?? title ?? _fallback();
  }

  String _fallback() => switch (statusCode) {
    401 => 'Please sign in again.',
    403 => 'You are not allowed to do that.',
    404 => 'Not found.',
    409 => 'That conflicts with the current state.',
    422 => 'That request was already sent with different details.',
    503 => 'The service is not available right now.',
    _ when statusCode >= 500 => 'Something went wrong on the server. Try again.',
    _ => 'The request failed ($statusCode).',
  };

  static Map<String, List<String>> _fieldErrors(Object? raw) {
    if (raw is! Map) return const {};
    return {
      for (final entry in raw.entries)
        entry.key.toString(): switch (entry.value) {
          final List<dynamic> list => list.map((e) => e.toString()).toList(),
          final value => [value.toString()],
        },
    };
  }

  @override
  String toString() => 'ApiException($statusCode, ${code ?? title ?? ''})';
}

/// The request never got an HTTP answer (no network, timeout, refused connection). Safe to retry.
class NetworkException implements Exception {
  const NetworkException(this.cause);

  final Object cause;

  String get message => 'Could not reach the server. Check your connection and try again.';

  @override
  String toString() => 'NetworkException($cause)';
}

/// A user-facing message for any error the data layer can throw.
String describeError(Object error) => switch (error) {
  final ApiException e => e.message,
  final NetworkException e => e.message,
  _ => 'Something went wrong.',
};
