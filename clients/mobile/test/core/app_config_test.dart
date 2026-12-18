import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/config/app_config.dart';

void main() {
  AppConfig config({String gateway = 'http://10.0.2.2:18090', Uri? kyc, Uri? wallet, String? realtime}) {
    return AppConfig.throughGateway(
      authMode: AuthMode.none,
      gatewayUrl: Uri.parse(gateway),
      sandboxUrl: Uri.parse('http://10.0.2.2:18099'),
      chabiUrl: Uri.parse('http://10.0.2.2:18080'),
      clientId: '',
      kycApiUrl: kyc,
      walletApiUrl: wallet,
      realtimeUrl: realtime,
    );
  }

  test('derives every service from the gateway', () {
    final derived = config();

    expect(derived.kycApiUrl.toString(), 'http://10.0.2.2:18090/kyc');
    expect(derived.walletApiUrl.toString(), 'http://10.0.2.2:18090/wallet');
    expect(derived.realtimeUrl.toString(), 'ws://10.0.2.2:18090/realtime/ws');
    expect(derived.sandboxUrl.toString(), 'http://10.0.2.2:18099');
  });

  test('keeps a base path and switches https to wss', () {
    final derived = config(gateway: 'https://wallet.example/edge/');

    expect(derived.kycApiUrl.toString(), 'https://wallet.example/edge/kyc');
    expect(derived.realtimeUrl.toString(), 'wss://wallet.example/edge/realtime/ws');
  });

  test('a service URL bypasses the gateway, an empty realtime URL turns live updates off', () {
    final derived = config(kyc: Uri.parse('http://10.0.2.2:8080'), realtime: '');

    expect(derived.kycApiUrl.toString(), 'http://10.0.2.2:8080');
    expect(derived.walletApiUrl.toString(), 'http://10.0.2.2:18090/wallet');
    expect(derived.realtimeUrl, isNull);
    expect(config(realtime: 'ws://10.0.2.2:18086/ws').realtimeUrl.toString(), 'ws://10.0.2.2:18086/ws');
  });
}
