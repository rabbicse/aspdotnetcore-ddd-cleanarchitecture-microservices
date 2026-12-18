import 'dart:async';
import 'dart:convert';
import 'dart:io' show SocketException;

import 'package:http/http.dart' as http;

import '../dev/dev_journal.dart';
import 'api_exception.dart';

/// Supplies the bearer token for API calls. The default sends none (auth off).
abstract interface class AccessTokenSource {
  /// The current access token, or `null` to send the request without one.
  Future<String?> accessToken();

  /// Called once after a `401`; returns `true` when a new token was obtained and the request should be retried.
  Future<bool> refresh();
}

class NoAccessToken implements AccessTokenSource {
  const NoAccessToken();

  @override
  Future<String?> accessToken() async => null;

  @override
  Future<bool> refresh() async => false;
}

/// A successful response: status, headers (lower-case names) and the decoded JSON body (or `null`).
class ApiResponse {
  const ApiResponse(this.statusCode, this.headers, this.body);

  final int statusCode;
  final Map<String, String> headers;
  final Object? body;

  Map<String, dynamic> get json => body as Map<String, dynamic>;
}

/// A small JSON-over-HTTP client for one API base URL.
///
/// Adds `Authorization: Bearer` when a token is available, retries once after a token refresh on `401`, turns
/// non-2xx answers into [ApiException] and transport failures into [NetworkException]. With a [DevJournal], every
/// attempt is recorded for the developer panel (method, path, status, time, idempotency key, correlation id; never
/// a body or a token).
class ApiClient {
  ApiClient({
    required http.Client httpClient,
    required this._baseUrl,
    this._tokens = const NoAccessToken(),
    this.timeout = const Duration(seconds: 15),
    this._journal,
  }) : _http = httpClient;

  final http.Client _http;
  final Uri _baseUrl;
  final AccessTokenSource _tokens;
  final Duration timeout;
  final DevJournal? _journal;

  Future<ApiResponse> get(String path, {Map<String, String>? query}) => send('GET', path, query: query);

  Future<ApiResponse> post(String path, {Object? body, Map<String, String>? headers}) =>
      send('POST', path, body: body, headers: headers);

  Future<ApiResponse> send(
    String method,
    String path, {
    Map<String, String>? query,
    Object? body,
    Map<String, String>? headers,
  }) async {
    final uri = resolve(path, query);
    var response = await _send(method, uri, body, headers);
    if (response.statusCode == 401 && _isTokenRefusal(response) && await _tokens.refresh()) {
      response = await _send(method, uri, body, headers);
    }
    // JSON is UTF-8 (RFC 8259), whatever charset the Content-Type names or omits.
    final text = utf8.decode(response.bodyBytes, allowMalformed: true);
    if (response.statusCode < 200 || response.statusCode >= 300) {
      throw ApiException.fromResponse(response.statusCode, text);
    }
    return ApiResponse(response.statusCode, response.headers, text.isEmpty ? null : jsonDecode(text));
  }

  /// Whether a `401` is about the access token (so a refresh may help). Chabi also answers `401` for a wrong
  /// current password or MFA code (`invalid_credentials`, `invalid_mfa_code`, ...): refreshing and sending the
  /// request again would only count a second wrong guess, so only its token codes (or no code: the KYC and Wallet
  /// APIs answer an empty body) lead to a refresh.
  static bool _isTokenRefusal(http.Response response) {
    final code = ApiException.fromResponse(
      response.statusCode,
      utf8.decode(response.bodyBytes, allowMalformed: true),
    ).code;
    return code == null || code == 'invalid_token' || code == 'unauthenticated';
  }

  /// The absolute URL of [path] (which may contain its own query) under the base URL.
  Uri resolve(String path, [Map<String, String>? query]) {
    final base = _baseUrl.toString().endsWith('/') ? _baseUrl : Uri.parse('$_baseUrl/');
    final uri = base.resolve(path.startsWith('/') ? path.substring(1) : path);
    return query == null ? uri : uri.replace(queryParameters: {...uri.queryParameters, ...query});
  }

  Future<http.Response> _send(String method, Uri uri, Object? body, Map<String, String>? headers) async {
    final request = http.Request(method, uri)..headers['Accept'] = 'application/json, application/problem+json';
    final token = await _tokens.accessToken();
    if (token != null) request.headers['Authorization'] = 'Bearer $token';
    if (body != null) {
      request.headers['Content-Type'] = 'application/json';
      request.body = jsonEncode(body);
    }
    if (headers != null) request.headers.addAll(headers);
    final watch = Stopwatch()..start();
    void record({http.Response? response, String? error}) => _journal?.recordHttp(
      method: method,
      uri: uri,
      requestHeaders: request.headers,
      responseHeaders: response?.headers ?? const {},
      status: response?.statusCode,
      elapsed: watch.elapsed,
      error: error,
    );
    try {
      final streamed = await _http.send(request).timeout(timeout);
      final response = await http.Response.fromStream(streamed).timeout(timeout);
      record(response: response);
      return response;
    } on TimeoutException catch (e) {
      record(error: 'timeout');
      throw NetworkException(e);
    } on SocketException catch (e) {
      record(error: 'no connection');
      throw NetworkException(e);
    } on http.ClientException catch (e) {
      record(error: 'no connection');
      throw NetworkException(e);
    }
  }
}
