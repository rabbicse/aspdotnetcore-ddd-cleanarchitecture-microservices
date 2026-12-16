import '../../../core/http/api_client.dart';
import '../../../core/http/api_exception.dart';
import '../domain/wallet_models.dart';

/// Wallet's HTTP API: the wallet, its ledger, top-ups, transfers and withdrawals.
///
/// Every money-moving call takes an `Idempotency-Key`; callers reuse the key when they retry the same request.
class WalletApi {
  WalletApi(this._client);

  final ApiClient _client;

  /// The customer's wallet, or `null` until Wallet has opened it (it does so after KYC verifies the customer).
  Future<Wallet?> walletOfCustomer(String customerId) async {
    try {
      return Wallet.fromJson((await _client.get('/api/wallets', query: {'customerId': customerId})).json);
    } on ApiException catch (e) {
      if (e.isNotFound) return null;
      rethrow;
    }
  }

  Future<Wallet> wallet(String walletId) async => Wallet.fromJson((await _client.get('/api/wallets/$walletId')).json);

  Future<List<LedgerEntry>> ledger(String walletId, {int limit = 50}) async {
    final response = await _client.get('/api/wallets/$walletId/ledger', query: {'limit': '$limit'});
    return [for (final entry in response.body as List<dynamic>) LedgerEntry.fromJson(entry as Map<String, dynamic>)];
  }

  Future<TopUpResult> topUp(String walletId, {required int amount, required String idempotencyKey}) async {
    final response = await _client.post(
      '/api/wallets/$walletId/top-ups',
      body: {'amount': amount},
      headers: {'Idempotency-Key': idempotencyKey},
    );
    final replayed = response.headers['idempotency-replayed']?.toLowerCase() == 'true';
    return TopUpResult.fromJson(response.json, replayed: replayed);
  }

  /// Starts a transfer; returns its id. The transfer is screened asynchronously: follow it with [transfer].
  Future<String> startTransfer({
    required String fromWalletId,
    required String toWalletId,
    required int amount,
    required String idempotencyKey,
  }) async {
    final response = await _client.post(
      '/api/transfers',
      body: {'fromWalletId': fromWalletId, 'toWalletId': toWalletId, 'amount': amount},
      headers: {'Idempotency-Key': idempotencyKey},
    );
    return response.json['transferId'] as String;
  }

  Future<Transfer> transfer(String transferId) async =>
      Transfer.fromJson((await _client.get('/api/transfers/$transferId')).json);

  /// Starts a withdrawal; returns its id. The bank payout runs asynchronously: follow it with [withdrawal].
  Future<String> startWithdrawal({
    required String walletId,
    required int amount,
    required String bankAccountRef,
    required String idempotencyKey,
  }) async {
    final response = await _client.post(
      '/api/withdrawals',
      body: {'walletId': walletId, 'amount': amount, 'bankAccountRef': bankAccountRef},
      headers: {'Idempotency-Key': idempotencyKey},
    );
    return response.json['withdrawalId'] as String;
  }

  Future<Withdrawal> withdrawal(String withdrawalId) async =>
      Withdrawal.fromJson((await _client.get('/api/withdrawals/$withdrawalId')).json);
}
