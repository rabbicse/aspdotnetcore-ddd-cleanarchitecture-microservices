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

  /// Returns the token payload: `access_token`, `refresh_token`, `expires_in`, ... and, on an application that tracks
  /// devices, `device` (`{"id", "token"}`; the `chd_…` token only when this sign-in made a new device).
  ///
  /// [deviceToken] is the token an earlier sign-in on this phone returned: Chabi then knows the device (no new-device
  /// email) and may skip the MFA step if the device was remembered. An unknown token is never an error: Chabi makes a
  /// new device and returns its token.
  Future<Map<String, dynamic>> login({required String email, required String password, String? deviceToken}) async {
    final response = await _client.post(
      '/api/v1/auth/login',
      body: {
        'client_id': clientId,
        'email': email,
        'password': password,
        if (deviceToken != null && deviceToken.isNotEmpty) 'device_token': deviceToken,
      },
    );
    return response.json['data'] as Map<String, dynamic>;
  }

  /// The second sign-in step for a user with MFA: the `mfa_token` from the `401 mfa_required` answer of [login]
  /// with a six-digit TOTP code or a recovery code (Chabi ignores case, spaces and dashes in those). Returns the
  /// token payload as [login] does. A wrong code is `401 invalid_mfa_code` (the token can be tried again until it
  /// expires); an expired token is `401 invalid_mfa_token` (start again with the password).
  ///
  /// [deviceToken] as for [login]; [rememberDevice] asks Chabi to skip this step on the device for later password
  /// sign-ins until its `trusted_until` (the tenant's `mfa_remember_days`; ignored when that is 0).
  Future<Map<String, dynamic>> loginMfa({
    required String mfaToken,
    required String code,
    String? deviceToken,
    bool rememberDevice = false,
  }) async {
    final response = await _client.post(
      '/api/v1/auth/login/mfa',
      body: {
        'client_id': clientId,
        'mfa_token': mfaToken,
        'mfa_code': code,
        if (deviceToken != null && deviceToken.isNotEmpty) 'device_token': deviceToken,
        if (rememberDevice) 'remember_device': true,
      },
    );
    return response.json['data'] as Map<String, dynamic>;
  }

  /// Emails a password reset token (valid 1 hour). Chabi answers `202` whether or not the address has an account.
  Future<void> forgotPassword(String email) async {
    await _client.post('/api/v1/auth/password/forgot', body: {'client_id': clientId, 'email': email});
  }

  /// Sets a new password with the `chp_…` token from the reset email (`204`). Revokes every session of the user and
  /// clears a lockout; an invalid, used or expired token is `400 invalid_verification_token`.
  Future<void> resetPassword({required String token, required String newPassword}) async {
    await _client.post('/api/v1/auth/password/reset', body: {'token': token, 'new_password': newPassword});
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
