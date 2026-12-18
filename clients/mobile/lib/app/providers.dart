import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:http/http.dart' as http;

import '../core/config/app_config.dart';
import '../core/dev/dev_journal.dart';
import '../core/http/api_client.dart';
import '../core/storage/key_value_store.dart';
import '../features/app_lock/data/device_authenticator.dart';
import '../features/auth/data/auth_repository.dart';
import '../features/auth/data/chabi_account_api.dart';
import '../features/auth/data/chabi_auth_api.dart';
import '../features/notifications/data/messages_api.dart';
import '../features/onboarding/data/kyc_api.dart';
import '../features/wallet/data/wallet_api.dart';

/// The composition root: configuration, HTTP clients and APIs. Tests override the configuration, the HTTP client,
/// the store, the device authenticator and the clock.

final appConfigProvider = Provider<AppConfig>((ref) => AppConfig.fromEnvironment());

final httpClientProvider = Provider<http.Client>((ref) {
  final client = http.Client();
  ref.onDispose(client.close);
  return client;
});

/// The developer panel's journal of HTTP calls and realtime pushes (memory only, redacted).
final devJournalProvider = Provider<DevJournal>((ref) {
  final journal = DevJournal();
  ref.onDispose(journal.dispose);
  return journal;
});

final keyValueStoreProvider = Provider<KeyValueStore>((ref) => SecureKeyValueStore());

/// Biometrics or the device credential, for the app lock (`local_auth` on devices).
final deviceAuthenticatorProvider = Provider<DeviceAuthenticator>((ref) => LocalDeviceAuthenticator());

final clockProvider = Provider<DateTime Function()>((ref) => DateTime.now);

/// `null` when the app runs without login (`AUTH_MODE=none`).
final authRepositoryProvider = Provider<AuthRepository?>((ref) {
  final config = ref.watch(appConfigProvider);
  if (!config.requiresLogin) return null;
  final chabi = ApiClient(
    httpClient: ref.watch(httpClientProvider),
    baseUrl: config.chabiUrl,
    journal: ref.watch(devJournalProvider),
  );
  final repository = AuthRepository(
    api: ChabiAuthApi(chabi, clientId: config.clientId),
    store: ref.watch(keyValueStoreProvider),
    clock: ref.watch(clockProvider),
  );
  ref.onDispose(repository.dispose);
  return repository;
});

final _tokensProvider = Provider<AccessTokenSource>(
  (ref) => ref.watch(authRepositoryProvider) ?? const NoAccessToken(),
);

/// The signed-in user's Chabi self-service (MFA, password); `null` without login.
final chabiAccountApiProvider = Provider<ChabiAccountApi?>((ref) {
  final config = ref.watch(appConfigProvider);
  if (!config.requiresLogin) return null;
  return ChabiAccountApi(
    ApiClient(
      httpClient: ref.watch(httpClientProvider),
      baseUrl: config.chabiUrl,
      tokens: ref.watch(_tokensProvider),
      journal: ref.watch(devJournalProvider),
    ),
  );
});

final kycApiProvider = Provider<KycApi>((ref) {
  final http = ref.watch(httpClientProvider);
  return KycApi(
    ApiClient(
      httpClient: http,
      baseUrl: ref.watch(appConfigProvider).kycApiUrl,
      tokens: ref.watch(_tokensProvider),
      journal: ref.watch(devJournalProvider),
    ),
    storageClient: http,
    journal: ref.watch(devJournalProvider),
  );
});

final walletApiProvider = Provider<WalletApi>(
  (ref) => WalletApi(
    ApiClient(
      httpClient: ref.watch(httpClientProvider),
      baseUrl: ref.watch(appConfigProvider).walletApiUrl,
      tokens: ref.watch(_tokensProvider),
      journal: ref.watch(devJournalProvider),
    ),
  ),
);

final messagesApiProvider = Provider<MessagesApi>(
  (ref) => MessagesApi(
    ApiClient(
      httpClient: ref.watch(httpClientProvider),
      baseUrl: ref.watch(appConfigProvider).sandboxUrl,
      journal: ref.watch(devJournalProvider),
    ),
  ),
);
