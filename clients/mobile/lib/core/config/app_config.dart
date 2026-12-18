/// How the app signs users in.
enum AuthMode {
  /// No login: the stack runs with auth off and the customer id is kept on the device.
  none,

  /// Email and password against Chabi through the public `wallet-app` client.
  chabi,
}

/// Build-time configuration, read from `--dart-define` values.
///
/// The app reaches the platform through the API gateway (`GATEWAY_URL`): KYC on `{gateway}/kyc`, Wallet on
/// `{gateway}/wallet` and live updates on `{gateway}/realtime/ws` (the gateway strips the prefix). `KYC_API_URL`,
/// `WALLET_API_URL` and `REALTIME_URL` still override one service each (a service run on its own). The message
/// sandbox (a dev tool) and Chabi (the identity provider) are not behind the gateway and keep their own URLs.
///
/// Defaults point at the Android emulator's alias for the host machine (10.0.2.2) and the host ports the Docker
/// stack publishes.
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
    this.appLockAfter = const Duration(minutes: 2),
  });

  /// Derives the service URLs from the gateway's base URL. [kycApiUrl] and [walletApiUrl] override one service
  /// each; [realtimeUrl] overrides the WebSocket, and an empty one turns live updates off.
  factory AppConfig.throughGateway({
    required AuthMode authMode,
    required Uri gatewayUrl,
    required Uri sandboxUrl,
    required Uri chabiUrl,
    required String clientId,
    Uri? kycApiUrl,
    Uri? walletApiUrl,
    String? realtimeUrl,
    Duration appLockAfter = const Duration(minutes: 2),
  }) {
    return AppConfig(
      authMode: authMode,
      kycApiUrl: kycApiUrl ?? gatewayRoute(gatewayUrl, 'kyc'),
      walletApiUrl: walletApiUrl ?? gatewayRoute(gatewayUrl, 'wallet'),
      sandboxUrl: sandboxUrl,
      chabiUrl: chabiUrl,
      clientId: clientId,
      realtimeUrl: realtimeUrl == null ? gatewaySocket(gatewayUrl) : _optionalUri(realtimeUrl),
      appLockAfter: appLockAfter,
    );
  }

  factory AppConfig.fromEnvironment() {
    const mode = String.fromEnvironment('AUTH_MODE', defaultValue: 'none');
    // Defined but empty (`--dart-define=REALTIME_URL=`) turns live updates off; undefined means "through the gateway".
    const hasRealtimeUrl = bool.hasEnvironment('REALTIME_URL');
    return AppConfig.throughGateway(
      authMode: mode.toLowerCase() == 'chabi' ? AuthMode.chabi : AuthMode.none,
      gatewayUrl: Uri.parse(const String.fromEnvironment('GATEWAY_URL', defaultValue: 'http://10.0.2.2:18090')),
      kycApiUrl: _optionalUri(const String.fromEnvironment('KYC_API_URL')),
      walletApiUrl: _optionalUri(const String.fromEnvironment('WALLET_API_URL')),
      realtimeUrl: hasRealtimeUrl ? const String.fromEnvironment('REALTIME_URL') : null,
      sandboxUrl: Uri.parse(const String.fromEnvironment('SANDBOX_URL', defaultValue: 'http://10.0.2.2:18099')),
      chabiUrl: Uri.parse(const String.fromEnvironment('CHABI_URL', defaultValue: 'http://10.0.2.2:18080')),
      clientId: const String.fromEnvironment('CLIENT_ID'),
      appLockAfter: const Duration(minutes: int.fromEnvironment('APP_LOCK_AFTER_MINUTES', defaultValue: 2)),
    );
  }

  final AuthMode authMode;
  final Uri kycApiUrl;
  final Uri walletApiUrl;
  final Uri sandboxUrl;
  final Uri chabiUrl;

  /// The `wallet-app` client id (`app_…`), printed by `identity-init`. Only used with [AuthMode.chabi].
  final String clientId;

  /// The Realtime service's WebSocket (live updates), by default the gateway's `/realtime/ws`; `null` (an empty
  /// `REALTIME_URL`) turns them off: polling only.
  final Uri? realtimeUrl;

  /// How often the app asks for state that changes asynchronously (KYC status, wallet, sagas).
  final Duration pollInterval;

  /// With the app lock on, how long the app may stay in the background before it asks again.
  final Duration appLockAfter;

  bool get requiresLogin => authMode == AuthMode.chabi;
}

Uri? _optionalUri(String value) => value.trim().isEmpty ? null : Uri.parse(value.trim());

/// A route of the gateway: `http://host:18090` + `kyc` → `http://host:18090/kyc` (a base path is kept).
Uri gatewayRoute(Uri gateway, String prefix) =>
    gateway.replace(path: '${gateway.path.replaceAll(RegExp(r'/+$'), '')}/$prefix');

/// The gateway's WebSocket route to Realtime: `http://host:18090` → `ws://host:18090/realtime/ws` (https → wss).
Uri gatewaySocket(Uri gateway) {
  final route = gatewayRoute(gateway, 'realtime/ws');
  return switch (route.scheme) {
    'https' => route.replace(scheme: 'wss'),
    'http' => route.replace(scheme: 'ws'),
    _ => route,
  };
}
