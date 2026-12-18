import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/polling/poll.dart';
import '../data/pending_top_ups.dart';
import '../domain/wallet_models.dart';

/// The customer's wallet, polled until Wallet has opened it (it does so after `kyc.customer-verified.v1`).
///
/// Signed in, it is the user's own wallet (`GET /api/wallets/me`, found by the token's `sub`). Without login the APIs
/// run with auth off, so there is no user and `/me` is always `404`: the wallet is looked up by the customer id kept
/// on the device instead.
final walletLookupProvider = StreamProvider.autoDispose.family<Wallet?, String>((ref, customerId) {
  final api = ref.watch(walletApiProvider);
  final config = ref.watch(appConfigProvider);
  return poll(
    () => config.requiresLogin ? api.myWallet() : api.walletOfCustomer(customerId),
    interval: config.pollInterval,
    isDone: (wallet) => wallet != null,
  );
});

/// The wallet's balance; invalidate it to refresh after moving money. Its history is in `wallet_history.dart`.
final walletProvider = FutureProvider.autoDispose.family<Wallet, String>(
  (ref, walletId) => ref.watch(walletApiProvider).wallet(walletId),
);

/// The ids of top-ups still waiting for the card gateway, kept on the device.
final pendingTopUpsStoreProvider = Provider<PendingTopUps>((ref) => PendingTopUps(ref.watch(keyValueStoreProvider)));

/// The wallet's top-ups the device is still following, each re-read (`GET /api/top-ups/{id}`). One that has become
/// final is returned this once (so the screen can show the outcome) and forgotten; one the server no longer knows
/// (`404`, `403`) is forgotten too. Invalidate it to check again.
final pendingTopUpsProvider = FutureProvider.autoDispose.family<List<TopUp>, String>((ref, walletId) async {
  final api = ref.watch(walletApiProvider);
  final pending = ref.watch(pendingTopUpsStoreProvider);
  final topUps = <TopUp>[];
  for (final id in await pending.ids(walletId)) {
    try {
      final topUp = await api.topUpStatus(id);
      topUps.add(topUp);
      if (topUp.outcome.isFinal) await pending.remove(walletId, id);
    } on ApiException catch (e) {
      if (!e.isNotFound && e.statusCode != 403) rethrow;
      await pending.remove(walletId, id);
    }
  }
  return topUps;
});

/// A top-up, polled until the card gateway's answer is applied; a final one is no longer followed on the device.
final topUpStatusProvider = StreamProvider.autoDispose.family<TopUp, String>((ref, topUpId) {
  final api = ref.watch(walletApiProvider);
  final pending = ref.watch(pendingTopUpsStoreProvider);
  return poll(
    () async {
      final topUp = await api.topUpStatus(topUpId);
      if (topUp.outcome.isFinal) await pending.remove(topUp.walletId, topUpId);
      return topUp;
    },
    interval: ref.watch(appConfigProvider).pollInterval,
    isDone: (topUp) => topUp.outcome.isFinal,
  );
});

/// A transfer, polled until screening has decided it.
final transferStatusProvider = StreamProvider.autoDispose.family<Transfer, String>((ref, transferId) {
  final api = ref.watch(walletApiProvider);
  return poll(
    () => api.transfer(transferId),
    interval: ref.watch(appConfigProvider).pollInterval,
    isDone: (transfer) => transfer.outcome.isFinal,
  );
});

/// A withdrawal, polled until the bank payout succeeded or failed.
final withdrawalStatusProvider = StreamProvider.autoDispose.family<Withdrawal, String>((ref, withdrawalId) {
  final api = ref.watch(walletApiProvider);
  return poll(
    () => api.withdrawal(withdrawalId),
    interval: ref.watch(appConfigProvider).pollInterval,
    isDone: (withdrawal) => withdrawal.outcome.isFinal,
  );
});
