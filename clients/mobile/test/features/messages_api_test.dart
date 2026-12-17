import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/features/notifications/data/messages_api.dart';

void main() {
  MessagesApi api(Object body, void Function(http.Request) inspect) => MessagesApi(
    ApiClient(
      baseUrl: Uri.parse('http://sandbox.test'),
      httpClient: MockClient((request) async {
        inspect(request);
        // No charset on purpose: the client reads JSON as UTF-8 regardless.
        return http.Response.bytes(utf8.encode(jsonEncode(body)), 200, headers: {'content-type': 'application/json'});
      }),
    ),
  );

  test('asks for the address derived from the customer id, newest first', () async {
    late Uri url;
    final messages = await api([
      {'id': 'm1', 'subject': 'Welcome', 'body': 'Your wallet is open.', 'createdOn': '2026-12-16T09:00:00Z'},
      {'id': 'm2', 'subject': 'Top-up', 'body': 'You added ৳500.00.', 'createdOn': '2026-12-16T10:00:00Z'},
    ], (r) => url = r.url).messagesFor('c1');

    expect(url.path, '/api/messages');
    expect(url.queryParameters['to'], 'customer-c1@wallet.example');
    expect(messages.map((m) => m.subject), ['Top-up', 'Welcome']);
  });

  test('accepts a wrapped list and other common field names', () async {
    final messages = await api({
      'messages': [
        {'ID': 'm1', 'Subject': 'Rejected', 'Snippet': 'We could not verify you.', 'Created': '2026-12-16T09:00:00Z'},
      ],
    }, (_) {}).messagesFor('c1');

    expect(messages.single.subject, 'Rejected');
    expect(messages.single.body, 'We could not verify you.');
    expect(messages.single.receivedOn, DateTime.utc(2026, 12, 16, 9));
  });
}
