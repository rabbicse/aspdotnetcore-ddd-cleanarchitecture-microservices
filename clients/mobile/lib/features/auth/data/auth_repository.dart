import 'dart:async';
import 'dart:convert';

import '../../../core/http/api_client.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/storage/key_value_store.dart';
import '../domain/auth_session.dart';
import '../domain/mfa.dart';
import 'chabi_auth_api.dart';

/// Owns the signed-in session: signs in and out, keeps the tokens in secure storage and refreshes them.
///
/// It is the [AccessTokenSource] of the KYC and Wallet clients. Refreshes are single-flight: concurrent requests
/// that find the token expired share one refresh, because Chabi's refresh tokens are single use.
class AuthRepository implements AccessTokenSource {
  AuthRepository({required this._api, required this._store, DateTime Function()? clock})
    : _clock = clock ?? DateTime.now;

  final ChabiAuthApi _api;
  final KeyValueStore _store;
  final DateTime Function() _clock;
  final _signedOut = StreamController<void>.broadcast();

  AuthSession? _session;
  Future<bool>? _refreshing;

  /// Fires when the session ends without the user asking (the refresh token was refused).
  Stream<void> get signedOut => _signedOut.stream;

  AuthSession? get session => _session;

  /// Loads a session saved by an earlier run.
  Future<AuthSession?> restore() async {
    final saved = await _store.read(StoreKeys.session);
    if (saved == null) return null;
    try {
      return _session = AuthSession.fromJson(jsonDecode(saved) as Map<String, dynamic>);
    } on Object {
      await _store.delete(StoreKeys.session);
      return null;
    }
  }

  /// Signs in with the password. Throws [MfaChallenge] when the account has MFA on: finish with [completeMfa].
  Future<AuthSession> signIn(String email, String password) async {
    final Map<String, dynamic> tokens;
    try {
      tokens = await _api.login(
        email: email,
        password: password,
        deviceToken: await _store.read(StoreKeys.deviceToken),
      );
    } on ApiException catch (e) {
      final mfaToken = e.details['mfa_token'];
      if (e.code != 'mfa_required' || mfaToken == null || mfaToken.isEmpty) rethrow;
      final seconds = int.tryParse(e.details['expires_in'] ?? '') ?? 300;
      throw MfaChallenge(
        mfaToken: mfaToken,
        email: email,
        expiresAt: _clock().add(Duration(seconds: seconds)),
      );
    }
    await _keepDeviceToken(tokens);
    return _save(AuthSession.fromTokens(tokens, email: email, now: _clock()));
  }

  /// The second step: a six-digit code from the authenticator app or a recovery code. An expired challenge is
  /// not sent (Chabi would answer `invalid_mfa_token`); the caller starts again with the password.
  ///
  /// [rememberDevice]: later password sign-ins on this phone skip the step until Chabi's `trusted_until`.
  Future<AuthSession> completeMfa(MfaChallenge challenge, String code, {bool rememberDevice = false}) async {
    if (challenge.isExpired(_clock())) throw const ApiException(401, code: 'invalid_mfa_token');
    final tokens = await _api.loginMfa(
      mfaToken: challenge.mfaToken,
      code: code.trim(),
      deviceToken: await _store.read(StoreKeys.deviceToken),
      rememberDevice: rememberDevice,
    );
    await _keepDeviceToken(tokens);
    return _save(AuthSession.fromTokens(tokens, email: challenge.email, now: _clock()));
  }

  /// Keeps the `device.token` of a sign-in that made a new device (the first one on this phone, or one whose token
  /// Chabi did not know any more: it then issues a new one, which replaces the old). A known device's answer has
  /// no token and changes nothing.
  Future<void> _keepDeviceToken(Map<String, dynamic> tokens) async {
    final device = tokens['device'];
    if (device is! Map) return;
    final token = device['token'];
    if (token is String && token.isNotEmpty) await _store.write(StoreKeys.deviceToken, token);
  }

  /// Asks Chabi to email a reset token. Succeeds whether or not the address has an account.
  Future<void> forgotPassword(String email) => _api.forgotPassword(email.trim());

  /// Sets a new password with the token from the reset email (bare or as the link that carries it).
  Future<void> resetPassword(String pastedToken, String newPassword) =>
      _api.resetPassword(token: extractResetToken(pastedToken), newPassword: newPassword);

  Future<AuthSession> register(String email, String password, {String? name}) async {
    await _api.register(email: email, password: password, name: name);
    return signIn(email, password);
  }

  Future<void> signOut() async {
    final session = _session;
    await _clear();
    if (session != null) {
      try {
        await _api.logout(session.refreshToken);
      } on Object {
        // The tokens are gone from the device either way; the access token expires on its own.
      }
    }
  }

  @override
  Future<String?> accessToken() async {
    final session = _session;
    if (session == null) return null;
    if (session.isExpiring(_clock()) && !await refresh()) return null;
    return _session?.accessToken;
  }

  @override
  Future<bool> refresh() => _refreshing ??= _refresh().whenComplete(() => _refreshing = null);

  Future<bool> _refresh() async {
    final session = _session;
    if (session == null) return false;
    try {
      final tokens = await _api.refresh(session.refreshToken);
      await _save(AuthSession.fromTokens(tokens, email: session.email, now: _clock()));
      return true;
    } on ApiException catch (e) {
      // Chabi failing or rate limiting says nothing about the token: keep the session for the next try.
      if (!isRefusal(e)) rethrow;
      // Refused (expired, reused or revoked; Chabi answers 401 invalid_refresh_token or refresh_token_reused):
      // the user has to sign in again.
      await _clear();
      _signedOut.add(null);
      return false;
    }
    // A NetworkException propagates: the session may still be valid once the network is back.
  }

  /// Whether Chabi refused the refresh token itself (a 4xx other than 408 and 429), as opposed to failing.
  static bool isRefusal(ApiException e) =>
      e.statusCode >= 400 && e.statusCode < 500 && e.statusCode != 408 && e.statusCode != 429;

  Future<AuthSession> _save(AuthSession session) async {
    _session = session;
    await _store.write(StoreKeys.session, jsonEncode(session.toJson()));
    return session;
  }

  /// Forgets the session and the user's data. The device token stays: it names this phone, not the session (as
  /// the web app's `wallet_dt` cookie outlives sign-out).
  Future<void> _clear() async {
    _session = null;
    await _store.delete(StoreKeys.session);
    await _store.delete(StoreKeys.customerId);
  }

  void dispose() => _signedOut.close();
}
