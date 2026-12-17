/// How the app signs users in.
enum AuthMode {
  /// No login: the stack runs with auth off and the customer id is kept on the device.
  none,

  /// Email and password against Chabi through the public `wallet-app` client.
  chabi,
}

/// Build-time configuration, read from `--dart-define` values.
///
/// Defaults point at the Android emulator's alias for the host machine (10.0.2.2) and the
/// host ports the Docker stack publishes.
class AppConfig {
  const AppConfig({
    required this.authMode,
    required this.kycApiUrl,
    required this.walletApiUrl,
    required this.sandboxUrl,
    required this.chabiUrl,
    required this.clientId,
    this.realtimeUrl,
    this.pollInterval = const Duration(seconds: 3),
  });

  factory AppConfig.fromEnvironment() {
    const mode = String.fromEnvironment('AUTH_MODE', defaultValue: 'none');
    return AppConfig(
      authMode: mode.toLowerCase() == 'chabi' ? AuthMode.chabi : AuthMode.none,
      kycApiUrl: Uri.parse(const String.fromEnvironment('KYC_API_URL', defaultValue: 'http://10.0.2.2:8080')),
      walletApiUrl: Uri.parse(const String.fromEnvironment('WALLET_API_URL', defaultValue: 'http://10.0.2.2:18081')),
      sandboxUrl: Uri.parse(const String.fromEnvironment('SANDBOX_URL', defaultValue: 'http://10.0.2.2:18099')),
      chabiUrl: Uri.parse(const String.fromEnvironment('CHABI_URL', defaultValue: 'http://10.0.2.2:18080')),
      clientId: const String.fromEnvironment('CLIENT_ID'),
      realtimeUrl: _optionalUri(const String.fromEnvironment('REALTIME_URL', defaultValue: 'ws://10.0.2.2:18086/ws')),
    );
  }

  final AuthMode authMode;
  final Uri kycApiUrl;
  final Uri walletApiUrl;
  final Uri sandboxUrl;
  final Uri chabiUrl;

  /// The `wallet-app` client id (`app_…`), printed by `identity-init`. Only used with [AuthMode.chabi].
  final String clientId;

  /// The Realtime service's WebSocket (live updates); `null` (an empty `REALTIME_URL`) turns them off: polling only.
  final Uri? realtimeUrl;

  /// How often the app asks for state that changes asynchronously (KYC status, wallet, sagas).
  final Duration pollInterval;

  bool get requiresLogin => authMode == AuthMode.chabi;
}

Uri? _optionalUri(String value) => value.trim().isEmpty ? null : Uri.parse(value.trim());
