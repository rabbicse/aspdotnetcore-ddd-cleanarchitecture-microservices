import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/http/api_client.dart';
import '../data/realtime_client.dart';
import '../domain/realtime_push.dart';

/// The Realtime client: the gateway's `/realtime/ws` (`GATEWAY_URL`), or `--dart-define=REALTIME_URL=...` (empty: off),
/// and the sign-in mode.
final realtimeClientProvider = Provider<RealtimeClient>((ref) {
  final config = ref.watch(appConfigProvider);
  final AccessTokenSource tokens = ref.watch(authRepositoryProvider) ?? const NoAccessToken();
  return RealtimeClient(
    url: config.realtimeUrl,
    tokens: tokens,
    signedIn: config.requiresLogin,
    journal: ref.watch(devJournalProvider),
  );
});

/// Live pushes about one wallet (and each reconnect's `hello`). Screens listen to it and re-read their data; their
/// polling stays as the fallback when the service is unreachable.
final walletPushesProvider = StreamProvider.autoDispose.family<RealtimePush, String>(
  (ref, walletId) => ref.watch(realtimeClientProvider).pushes(walletId: walletId),
);
