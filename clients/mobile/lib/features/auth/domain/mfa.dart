/// The password was right, but the account has MFA on: sign-in finishes with a code (`POST /api/v1/auth/login/mfa`).
///
/// Thrown by `AuthRepository.signIn`. The [mfaToken] is short lived (5 minutes) and stays in memory only.
class MfaChallenge implements Exception {
  const MfaChallenge({required this.mfaToken, required this.email, required this.expiresAt});

  final String mfaToken;
  final String email;
  final DateTime expiresAt;

  bool isExpired(DateTime now) => !now.isBefore(expiresAt);

  @override
  String toString() => 'MfaChallenge(expiresAt: $expiresAt)';
}

/// `GET /api/v1/users/me/mfa`.
class MfaStatus {
  const MfaStatus({required this.enabled, required this.recoveryCodesLeft, this.enabledAt});

  factory MfaStatus.fromJson(Map<String, dynamic> json) => MfaStatus(
    enabled: json['enabled'] as bool? ?? false,
    recoveryCodesLeft: (json['recovery_codes_left'] as num?)?.toInt() ?? 0,
    enabledAt: switch (json['enabled_at']) {
      final String value => DateTime.tryParse(value),
      _ => null,
    },
  );

  final bool enabled;
  final int recoveryCodesLeft;
  final DateTime? enabledAt;
}

/// A new authenticator-app secret (`POST /api/v1/users/me/mfa/totp`), returned once. MFA stays off until it is
/// confirmed with a code, within [expiresIn].
class TotpSetup {
  const TotpSetup({required this.secret, required this.otpauthUri, required this.expiresIn});

  factory TotpSetup.fromJson(Map<String, dynamic> json) => TotpSetup(
    secret: json['secret'] as String,
    otpauthUri: json['otpauth_uri'] as String,
    expiresIn: Duration(seconds: (json['expires_in'] as num?)?.toInt() ?? 600),
  );

  /// Base32, for typing (or pasting) into an authenticator app on the same phone.
  final String secret;

  /// `otpauth://totp/...`, shown as a QR code. Contains the secret.
  final String otpauthUri;
  final Duration expiresIn;

  @override
  String toString() => 'TotpSetup(<hidden>)';
}

/// Takes the reset token out of whatever the user pasted: the bare `chp_…` token, or a link from the reset email
/// that carries it as `?token=`.
String extractResetToken(String pasted) {
  final text = pasted.trim();
  final uri = Uri.tryParse(text);
  if (uri != null && uri.hasScheme) {
    final token = uri.queryParameters['token'];
    if (token != null && token.isNotEmpty) return token;
  }
  final match = RegExp(r'chp_[A-Za-z0-9_\-]+').firstMatch(text);
  return match?.group(0) ?? text;
}
