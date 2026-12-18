import '../../../core/http/api_client.dart';
import '../../../core/http/api_exception.dart';
import '../domain/wallet_models.dart';

/// Wallet's HTTP API: the wallet, its ledger, top-ups, transfers and withdrawals.
///
/// Every money-moving call takes an `Idempotency-Key`; callers reuse the key when they retry the same request.
class WalletApi {
  WalletApi(this._client);

  final ApiClient _client;

  /// `GET /api/wallets/me`: the signed-in user's own wallet (its owner is the token's `sub`), or `null` until Wallet
  /// has opened it. With auth off there is no user and the answer is always `null`: use [walletOfCustomer] then.
  Future<Wallet?> myWallet() => _findWallet('/api/wallets/me');

  /// A customer's wallet, or `null` until Wallet has opened it (it does so after KYC verifies the customer). The
  /// owner and operators get the whole wallet; anyone else only its id, customer and currency (enough for a transfer).
  Future<Wallet?> walletOfCustomer(String customerId) => _findWallet('/api/wallets', query: {'customerId': customerId});

  Future<Wallet?> _findWallet(String path, {Map<String, String>? query}) async {
    try {
      return Wallet.fromJson((await _client.get(path, query: query)).json);
    } on ApiException catch (e) {
      if (e.isNotFound) return null;
      rethrow;
    }
  }

  Future<Wallet> wallet(String walletId) async => Wallet.fromJson((await _client.get('/api/wallets/$walletId')).json);

  /// The newest [limit] ledger entries (1..500). The ledger has no `offset`: page it by asking for more.
  Future<List<LedgerEntry>> ledger(String walletId, {int limit = 50}) async {
    final response = await _client.get('/api/wallets/$walletId/ledger', query: {'limit': '$limit'});
    return [for (final entry in response.body as List<dynamic>) LedgerEntry.fromJson(entry as Map<String, dynamic>)];
  }

  /// The wallet's transfers, sent **and** received, in every state, newest first: [limit] (1..500) after skipping
  /// the [offset] newest. A page shorter than [limit] is the last.
  Future<List<Transfer>> transfers(String walletId, {int limit = 50, int offset = 0}) async {
    final response = await _client.get(
      '/api/wallets/$walletId/transfers',
      query: {'limit': '$limit', 'offset': '$offset'},
    );
    return [for (final item in response.body as List<dynamic>) Transfer.fromJson(item as Map<String, dynamic>)];
  }

  /// The wallet's withdrawals in every state, newest first; paged like [transfers].
  Future<List<Withdrawal>> withdrawals(String walletId, {int limit = 50, int offset = 0}) async {
    final response = await _client.get(
      '/api/wallets/$walletId/withdrawals',
      query: {'limit': '$limit', 'offset': '$offset'},
    );
    return [for (final item in response.body as List<dynamic>) Withdrawal.fromJson(item as Map<String, dynamic>)];
  }

  /// Requests a top-up (`202`); returns its id and status. The card is charged asynchronously: follow it with
  /// [topUpStatus].
  Future<TopUpAccepted> topUp(String walletId, {required int amount, required String idempotencyKey}) async {
    final response = await _client.post(
      '/api/wallets/$walletId/top-ups',
      body: {'amount': amount},
      headers: {'Idempotency-Key': idempotencyKey},
    );
    final replayed = response.headers['idempotency-replayed']?.toLowerCase() == 'true';
    return TopUpAccepted.fromJson(response.json, replayed: replayed);
  }

  Future<TopUp> topUpStatus(String topUpId) async => TopUp.fromJson((await _client.get('/api/top-ups/$topUpId')).json);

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
