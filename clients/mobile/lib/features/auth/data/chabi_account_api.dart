import '../../../core/http/api_client.dart';
import '../domain/mfa.dart';

/// Chabi's self-service endpoints for the signed-in user (`/api/v1/users/me/...`), called with the user's access
/// token: MFA (TOTP with recovery codes) and the password.
///
/// A wrong password or code answers `401 invalid_credentials` / `invalid_mfa_code`; the [ApiClient] does not refresh
/// the token for those (see `ApiClient`), so a wrong guess is never sent twice.
class ChabiAccountApi {
  ChabiAccountApi(this._client);

  final ApiClient _client;

  Future<MfaStatus> mfaStatus() async {
    final response = await _client.get('/api/v1/users/me/mfa');
    return MfaStatus.fromJson(response.json['data'] as Map<String, dynamic>);
  }

  /// Starts setting up an authenticator app; needs the password. Calling it again replaces the earlier secret.
  /// `403 mfa_unavailable` when the server has no `CHABI_MFA_KEY`; `409 mfa_already_enabled` when MFA is on.
  Future<TotpSetup> beginTotp({required String password}) async {
    final response = await _client.post('/api/v1/users/me/mfa/totp', body: {'password': password});
    return TotpSetup.fromJson(response.json['data'] as Map<String, dynamic>);
  }

  /// Turns MFA on with a code from the app and returns the ten recovery codes, once. Ends the user's other sessions;
  /// this one stays. `409 mfa_not_started` when the setup expired (10 minutes).
  Future<List<String>> confirmTotp({required String code}) async {
    final response = await _client.post('/api/v1/users/me/mfa/totp/confirm', body: {'mfa_code': code});
    return _codes(response);
  }

  /// Replaces the recovery codes (the old ones stop working); needs the password and a code (TOTP or recovery).
  Future<List<String>> regenerateRecoveryCodes({required String password, required String code}) async {
    final response = await _client.post(
      '/api/v1/users/me/mfa/recovery-codes',
      body: {'password': password, 'mfa_code': code},
    );
    return _codes(response);
  }

  /// Turns MFA off (`204`); needs the password and a code (TOTP or recovery).
  Future<void> disableMfa({required String password, required String code}) async {
    await _client.post('/api/v1/users/me/mfa/disable', body: {'password': password, 'mfa_code': code});
  }

  /// Changes the password (`204`). Revokes every other session of the user; this one stays signed in. A wrong
  /// current password is `401 invalid_credentials` and counts towards the account lock.
  Future<void> changePassword({required String currentPassword, required String newPassword}) async {
    await _client.post(
      '/api/v1/users/me/password',
      body: {'current_password': currentPassword, 'new_password': newPassword},
    );
  }

  static List<String> _codes(ApiResponse response) {
    final data = response.json['data'] as Map<String, dynamic>;
    return (data['recovery_codes'] as List<dynamic>).map((c) => c as String).toList();
  }
}
