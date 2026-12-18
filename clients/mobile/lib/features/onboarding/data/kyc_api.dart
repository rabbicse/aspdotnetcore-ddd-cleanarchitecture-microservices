import 'dart:typed_data';

import 'package:http/http.dart' as http;

import '../../../core/dev/dev_journal.dart';
import '../../../core/http/api_client.dart';
import '../../../core/http/api_exception.dart';
import '../domain/customer.dart';

/// KYC's customer endpoints.
class KycApi {
  KycApi(this._client, {required http.Client storageClient, this._journal}) : _storage = storageClient;

  final ApiClient _client;

  /// Records the upload to object storage for the developer panel (the signature is redacted there).
  final DevJournal? _journal;

  /// Talks to object storage for presigned uploads: no API base URL, no bearer token.
  final http.Client _storage;

  /// `POST /api/customers` → the new customer's id.
  Future<String> register(NewCustomer customer) async {
    final response = await _client.post('/api/customers', body: customer.toJson());
    return response.json['id'] as String;
  }

  /// `GET /api/customers/{id}`; `null` while the read model has not caught up yet (or the id is unknown).
  Future<Customer?> customer(String id) => _getCustomer('/api/customers/$id');

  /// `GET /api/customers/me`: the caller's own customer (signed in only); `null` when they have not registered.
  Future<Customer?> me() => _getCustomer('/api/customers/me');

  Future<Customer?> _getCustomer(String path) async {
    try {
      return Customer.fromJson((await _client.get(path)).json);
    } on ApiException catch (e) {
      if (e.isNotFound) return null;
      rethrow;
    }
  }

  /// Uploads a document the presigned way: declare it, PUT the bytes to storage, confirm.
  Future<String> uploadDocument({
    required String customerId,
    required DocumentKind kind,
    required String contentType,
    required Uint8List bytes,
  }) async {
    final declared = await _client.post(
      '/api/customers/$customerId/documents',
      body: {'kind': kind.apiName, 'contentType': contentType, 'size': bytes.length},
    );
    final documentId = declared.json['documentId'] as String;
    final uploadUrl = Uri.parse(declared.json['uploadUrl'] as String);
    final headers = (declared.json['headers'] as Map<String, dynamic>? ?? const {}).map(
      (name, value) => MapEntry(name, value.toString()),
    );

    final http.Response stored;
    final watch = Stopwatch()..start();
    try {
      // Send exactly the signed headers; the content type is part of the signature.
      stored = await _storage.put(uploadUrl, headers: headers, body: bytes);
    } on http.ClientException catch (e) {
      _journal?.recordHttp(
        method: 'PUT',
        uri: uploadUrl,
        requestHeaders: headers,
        elapsed: watch.elapsed,
        error: 'no connection',
      );
      throw NetworkException(e);
    }
    _journal?.recordHttp(
      method: 'PUT',
      uri: uploadUrl,
      requestHeaders: headers,
      responseHeaders: stored.headers,
      status: stored.statusCode,
      elapsed: watch.elapsed,
    );
    if (stored.statusCode < 200 || stored.statusCode >= 300) {
      throw ApiException(stored.statusCode, detail: 'The file could not be stored (${stored.statusCode}).');
    }

    await _client.post('/api/customers/$customerId/documents/$documentId/complete');
    return documentId;
  }
}

/// The content type KYC accepts for a picked file, from its name; `null` when the type is not allowed.
String? documentContentType(String fileName) {
  final name = fileName.toLowerCase();
  if (name.endsWith('.jpg') || name.endsWith('.jpeg')) return 'image/jpeg';
  if (name.endsWith('.png')) return 'image/png';
  if (name.endsWith('.pdf')) return 'application/pdf';
  return null;
}
