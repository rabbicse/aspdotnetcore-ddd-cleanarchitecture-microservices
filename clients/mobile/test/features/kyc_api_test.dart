import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/core/http/api_exception.dart';
import 'package:wallet_mobile/features/onboarding/data/kyc_api.dart';
import 'package:wallet_mobile/features/onboarding/domain/customer.dart';

class _StaticToken implements AccessTokenSource {
  @override
  Future<String?> accessToken() async => 'token';

  @override
  Future<bool> refresh() async => false;
}

void main() {
  test('registers a customer with the date of birth as a date', () async {
    late http.Request seen;
    final client = MockClient((request) async {
      seen = request;
      return http.Response('{"id":"c1"}', 201);
    });
    final api = KycApi(
      ApiClient(httpClient: client, baseUrl: Uri.parse('http://kyc.test')),
      storageClient: client,
    );

    final id = await api.register(
      NewCustomer(
        firstName: 'Ada',
        lastName: 'Lovelace',
        dateOfBirth: DateTime(1990, 5, 7),
        city: 'Dhaka',
        country: '',
      ),
    );

    expect(id, 'c1');
    expect(seen.url.path, '/api/customers');
    expect(jsonDecode(seen.body), {
      'firstName': 'Ada',
      'lastName': 'Lovelace',
      'dob': '1990-05-07',
      'customerAddress': {'city': 'Dhaka'},
    });
  });

  test('reads the customer, its status and documents; unknown is null', () async {
    final client = MockClient(
      (request) async => request.url.path.endsWith('/c1')
          ? http.Response(
              jsonEncode({
                'id': 'c1',
                'firstName': 'Ada',
                'lastName': 'Lovelace',
                'status': 'Rejected',
                'rejectionReason': 'sanctions-match',
                'documents': [
                  {
                    'documentId': 'd1',
                    'kind': 'Selfie',
                    'contentType': 'image/jpeg',
                    'size': 10,
                    'uploadedAt': '2026-12-16T09:00:00Z',
                  },
                ],
              }),
              200,
            )
          : http.Response('{"status":404}', 404),
    );
    final api = KycApi(
      ApiClient(httpClient: client, baseUrl: Uri.parse('http://kyc.test')),
      storageClient: client,
    );

    final customer = await api.customer('c1');
    expect(customer!.status, KycStatus.rejected);
    expect(customer.rejectionReason, 'sanctions-match');
    expect(customer.documents.single.kind, DocumentKind.selfie);
    expect(await api.customer('c2'), isNull);
  });

  test('uploads a document: declare, PUT to the presigned URL with its headers, complete', () async {
    final calls = <String>[];
    late http.Request put;
    final kyc = MockClient((request) async {
      calls.add('${request.method} ${request.url.path}');
      expect(request.headers['Authorization'], 'Bearer token');
      if (request.url.path.endsWith('/documents')) {
        expect(jsonDecode(request.body), {'kind': 'Selfie', 'contentType': 'image/jpeg', 'size': 3});
        return http.Response(
          jsonEncode({
            'documentId': 'd1',
            'uploadUrl': 'http://minio.test:19900/kyc-documents/customers/c1/d1?X-Amz-Signature=abc',
            'headers': {'Content-Type': 'image/jpeg'},
            'expiresAt': '2026-12-16T09:15:00Z',
          }),
          201,
        );
      }
      return http.Response('', 204);
    });
    final storage = MockClient((request) async {
      put = request;
      calls.add('${request.method} storage');
      return http.Response('', 200);
    });
    final api = KycApi(
      ApiClient(httpClient: kyc, baseUrl: Uri.parse('http://kyc.test'), tokens: _StaticToken()),
      storageClient: storage,
    );

    final id = await api.uploadDocument(
      customerId: 'c1',
      kind: DocumentKind.selfie,
      contentType: 'image/jpeg',
      bytes: Uint8List.fromList([1, 2, 3]),
    );

    expect(id, 'd1');
    expect(calls, ['POST /api/customers/c1/documents', 'PUT storage', 'POST /api/customers/c1/documents/d1/complete']);
    expect(put.url.queryParameters['X-Amz-Signature'], 'abc');
    expect(put.headers['Content-Type'], 'image/jpeg');
    expect(put.headers.containsKey('Authorization'), isFalse, reason: 'the bearer token must not leak to storage');
    expect(put.bodyBytes, [1, 2, 3]);
  });

  test('a refused upload stops before complete', () async {
    var completed = false;
    final kyc = MockClient((request) async {
      if (request.url.path.endsWith('/complete')) completed = true;
      return http.Response(jsonEncode({'documentId': 'd1', 'uploadUrl': 'http://minio.test/x', 'headers': {}}), 201);
    });
    final api = KycApi(
      ApiClient(httpClient: kyc, baseUrl: Uri.parse('http://kyc.test')),
      storageClient: MockClient((_) async => http.Response('SignatureDoesNotMatch', 403)),
    );

    await expectLater(
      api.uploadDocument(customerId: 'c1', kind: DocumentKind.selfie, contentType: 'image/png', bytes: Uint8List(1)),
      throwsA(isA<ApiException>()),
    );
    expect(completed, isFalse);
  });

  test('maps file names to the content types KYC accepts', () {
    expect(documentContentType('IMG_1.JPG'), 'image/jpeg');
    expect(documentContentType('scan.png'), 'image/png');
    expect(documentContentType('bill.pdf'), 'application/pdf');
    expect(documentContentType('photo.heic'), isNull);
  });
}
