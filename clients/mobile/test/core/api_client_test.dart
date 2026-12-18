import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/core/http/api_exception.dart';

class _Tokens implements AccessTokenSource {
  String token = 'old';
  int refreshes = 0;

  @override
  Future<String?> accessToken() async => token;

  @override
  Future<bool> refresh() async {
    refreshes++;
    token = 'new';
    return true;
  }
}

void main() {
  final base = Uri.parse('http://api.test:8080');

  test('sends JSON with the bearer token and decodes the answer', () async {
    late http.Request seen;
    final client = ApiClient(
      baseUrl: base,
      tokens: _Tokens(),
      httpClient: MockClient((request) async {
        seen = request;
        return http.Response('{"id":"c1"}', 201, headers: {'content-type': 'application/json'});
      }),
    );

    final response = await client.post('/api/customers', body: {'firstName': 'Ada'});

    expect(seen.url.toString(), 'http://api.test:8080/api/customers');
    expect(seen.headers['Authorization'], 'Bearer old');
    expect(seen.headers['Content-Type'], startsWith('application/json'));
    expect(jsonDecode(seen.body), {'firstName': 'Ada'});
    expect(response.statusCode, 201);
    expect(response.json['id'], 'c1');
  });

  test('sends no Authorization header without a token', () async {
    late http.Request seen;
    final client = ApiClient(
      baseUrl: base,
      httpClient: MockClient((request) async {
        seen = request;
        return http.Response('[]', 200);
      }),
    );
    await client.get('/api/wallets', query: {'customerId': 'c 1'});
    expect(seen.headers.containsKey('Authorization'), isFalse);
    expect(seen.url.query, 'customerId=c+1');
  });

  test('turns an RFC 9457 problem into an ApiException with field errors', () async {
    final client = ApiClient(
      baseUrl: base,
      httpClient: MockClient(
        (_) async => http.Response(
          jsonEncode({
            'title': 'One or more validation errors occurred.',
            'status': 400,
            'errors': {
              'FirstName': ["'First Name' must not be empty."],
            },
          }),
          400,
          headers: {'content-type': 'application/problem+json'},
        ),
      ),
    );

    final error = await client
        .post('/api/customers', body: {})
        .then<Object>((_) => fail('should throw'), onError: (Object e) => e);

    expect(error, isA<ApiException>());
    final problem = error as ApiException;
    expect(problem.statusCode, 400);
    expect(problem.fieldErrors['FirstName'], ["'First Name' must not be empty."]);
    expect(problem.message, "'First Name' must not be empty.");
  });

  test('reads a Chabi error envelope', () {
    final error = ApiException.fromResponse(
      401,
      '{"error":{"code":"invalid_credentials","message":"invalid email or password"},"meta":{}}',
    );
    expect(error.code, 'invalid_credentials');
    expect(error.message, 'invalid email or password');
  });

  test('falls back to a generic message when the body is empty or not JSON', () {
    expect(ApiException.fromResponse(409, '').message, 'That conflicts with the current state.');
    expect(ApiException.fromResponse(502, '<html>').message, contains('server'));
  });

  test('refreshes the token once after a 401 and retries', () async {
    final tokens = _Tokens();
    final seen = <String?>[];
    final client = ApiClient(
      baseUrl: base,
      tokens: tokens,
      httpClient: MockClient((request) async {
        seen.add(request.headers['Authorization']);
        return request.headers['Authorization'] == 'Bearer new'
            ? http.Response('{"ok":true}', 200)
            : http.Response('', 401);
      }),
    );

    final response = await client.get('/api/customers/me');

    expect(response.json['ok'], isTrue);
    expect(seen, ['Bearer old', 'Bearer new']);
    expect(tokens.refreshes, 1);
  });

  test('a Chabi 401 about the request itself (wrong password or code) is not refreshed', () async {
    final tokens = _Tokens();
    var calls = 0;
    final client = ApiClient(
      baseUrl: base,
      tokens: tokens,
      httpClient: MockClient((_) async {
        calls++;
        return http.Response('{"error":{"code":"invalid_credentials","message":"current password is incorrect"}}', 401);
      }),
    );

    await expectLater(client.post('/api/v1/users/me/password', body: {}), throwsA(isA<ApiException>()));

    expect(calls, 1);
    expect(tokens.refreshes, 0);
  });

  test('a transport failure is a NetworkException', () async {
    final client = ApiClient(
      baseUrl: base,
      httpClient: MockClient((_) async => throw http.ClientException('connection refused')),
    );
    expect(client.get('/x'), throwsA(isA<NetworkException>()));
  });
}
