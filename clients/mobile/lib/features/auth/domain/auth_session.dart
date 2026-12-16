/// The tokens Chabi issued for the signed-in user. Kept only in secure storage; never logged.
class AuthSession {
  const AuthSession({
    required this.accessToken,
    required this.refreshToken,
    required this.expiresAt,
    required this.email,
  });

  /// Reads Chabi's token payload (`data` of login and refresh).
  factory AuthSession.fromTokens(Map<String, dynamic> data, {required String email, required DateTime now}) =>
      AuthSession(
        accessToken: data['access_token'] as String,
        refreshToken: data['refresh_token'] as String,
        expiresAt: now.add(Duration(seconds: (data['expires_in'] as num?)?.toInt() ?? 900)),
        email: email,
      );

  factory AuthSession.fromJson(Map<String, dynamic> json) => AuthSession(
    accessToken: json['accessToken'] as String,
    refreshToken: json['refreshToken'] as String,
    expiresAt: DateTime.parse(json['expiresAt'] as String),
    email: json['email'] as String,
  );

  final String accessToken;
  final String refreshToken;
  final DateTime expiresAt;
  final String email;

  /// True shortly before the access token expires, so it is refreshed before a request fails.
  bool isExpiring(DateTime now) => !now.isBefore(expiresAt.subtract(const Duration(seconds: 30)));

  Map<String, dynamic> toJson() => {
    'accessToken': accessToken,
    'refreshToken': refreshToken,
    'expiresAt': expiresAt.toIso8601String(),
    'email': email,
  };

  @override
  String toString() => 'AuthSession(email: <hidden>, expiresAt: $expiresAt)';
}
