import '../../../core/http/api_client.dart';

/// Chabi's direct-login endpoints for the public `wallet-app` client (no client secret).
///
/// Every success is wrapped as `{"data": ..., "meta": {...}}`; errors as `{"error": {"code", "message"}}`.
class ChabiAuthApi {
  ChabiAuthApi(this._client, {required this.clientId});

  final ApiClient _client;
  final String clientId;

  /// Creates the user. Chabi returns the user only, no tokens: sign in afterwards.
  Future<void> register({required String email, required String password, String? name}) async {
    await _client.post(
      '/api/v1/auth/register',
      body: {
        'client_id': clientId,
        'email': email,
        'password': password,
        if (name != null && name.isNotEmpty) 'name': name,
      },
    );
  }

  /// Returns the token payload: `access_token`, `refresh_token`, `expires_in`, ...
  Future<Map<String, dynamic>> login({required String email, required String password}) async {
    final response = await _client.post(
      '/api/v1/auth/login',
      body: {'client_id': clientId, 'email': email, 'password': password},
    );
    return response.json['data'] as Map<String, dynamic>;
  }

  /// Exchanges a refresh token for new tokens: `POST /api/v1/auth/refresh` (JSON). The refresh token is single use and
  /// rotated: the answer carries the next one, and presenting a used one revokes the whole session.
  Future<Map<String, dynamic>> refresh(String refreshToken) async {
    final response = await _client.post(
      '/api/v1/auth/refresh',
      body: {'client_id': clientId, 'refresh_token': refreshToken},
    );
    return response.json['data'] as Map<String, dynamic>;
  }

  /// Ends the session on the server. Succeeds even for an unknown token.
  Future<void> logout(String refreshToken) async {
    await _client.post('/api/v1/auth/logout', body: {'client_id': clientId, 'refresh_token': refreshToken});
  }
}
