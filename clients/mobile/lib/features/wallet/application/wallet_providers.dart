import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/polling/poll.dart';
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

/// Balance and recent ledger entries; invalidate it to refresh after moving money.
final walletOverviewProvider = FutureProvider.autoDispose.family<WalletOverview, String>((ref, walletId) async {
  final api = ref.watch(walletApiProvider);
  final (wallet, ledger) = await (api.wallet(walletId), api.ledger(walletId)).wait;
  return WalletOverview(wallet, ledger);
});

class WalletOverview {
  const WalletOverview(this.wallet, this.ledger);

  final Wallet wallet;
  final List<LedgerEntry> ledger;
}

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
