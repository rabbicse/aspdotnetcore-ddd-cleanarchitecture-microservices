import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:http/http.dart' as http;

import '../core/config/app_config.dart';
import '../core/http/api_client.dart';
import '../core/storage/key_value_store.dart';
import '../features/auth/data/auth_repository.dart';
import '../features/auth/data/chabi_auth_api.dart';
import '../features/notifications/data/messages_api.dart';
import '../features/onboarding/data/kyc_api.dart';
import '../features/wallet/data/wallet_api.dart';

/// The composition root: configuration, HTTP clients and APIs. Tests override the first three.

final appConfigProvider = Provider<AppConfig>((ref) => AppConfig.fromEnvironment());

final httpClientProvider = Provider<http.Client>((ref) {
  final client = http.Client();
  ref.onDispose(client.close);
  return client;
});

final keyValueStoreProvider = Provider<KeyValueStore>((ref) => SecureKeyValueStore());

/// `null` when the app runs without login (`AUTH_MODE=none`).
final authRepositoryProvider = Provider<AuthRepository?>((ref) {
  final config = ref.watch(appConfigProvider);
  if (!config.requiresLogin) return null;
  final chabi = ApiClient(httpClient: ref.watch(httpClientProvider), baseUrl: config.chabiUrl);
  final repository = AuthRepository(
    api: ChabiAuthApi(chabi, clientId: config.clientId),
    store: ref.watch(keyValueStoreProvider),
  );
  ref.onDispose(repository.dispose);
  return repository;
});

final _tokensProvider = Provider<AccessTokenSource>(
  (ref) => ref.watch(authRepositoryProvider) ?? const NoAccessToken(),
);

final kycApiProvider = Provider<KycApi>((ref) {
  final http = ref.watch(httpClientProvider);
  return KycApi(
    ApiClient(httpClient: http, baseUrl: ref.watch(appConfigProvider).kycApiUrl, tokens: ref.watch(_tokensProvider)),
    storageClient: http,
  );
});

final walletApiProvider = Provider<WalletApi>(
  (ref) => WalletApi(
    ApiClient(
      httpClient: ref.watch(httpClientProvider),
      baseUrl: ref.watch(appConfigProvider).walletApiUrl,
      tokens: ref.watch(_tokensProvider),
    ),
  ),
);

final messagesApiProvider = Provider<MessagesApi>(
  (ref) => MessagesApi(
    ApiClient(httpClient: ref.watch(httpClientProvider), baseUrl: ref.watch(appConfigProvider).sandboxUrl),
  ),
);
