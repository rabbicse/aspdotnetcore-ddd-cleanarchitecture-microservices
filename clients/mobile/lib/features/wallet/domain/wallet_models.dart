/// Wallet API models. Amounts are minor units (poisha) of [currency] (`BDT`).
library;

DateTime? _date(Object? value) => value is String ? DateTime.tryParse(value) : null;

int _amount(Object? value) => (value as num?)?.toInt() ?? 0;

class Wallet {
  const Wallet({
    required this.walletId,
    required this.customerId,
    required this.balance,
    required this.availableBalance,
    required this.currency,
    required this.version,
    this.openedOn,
  });

  factory Wallet.fromJson(Map<String, dynamic> json) => Wallet(
    walletId: json['walletId'] as String,
    customerId: json['customerId'] as String,
    balance: _amount(json['balance']),
    availableBalance: _amount(json['availableBalance']),
    currency: json['currency'] as String? ?? 'BDT',
    version: (json['version'] as num?)?.toInt() ?? 0,
    openedOn: _date(json['openedOn']),
  );

  final String walletId;
  final String customerId;

  /// Money in the wallet, including any held for a transfer or withdrawal in progress.
  final int balance;

  /// What can be spent now: [balance] minus open holds.
  final int availableBalance;
  final String currency;
  final int version;
  final DateTime? openedOn;

  int get held => balance - availableBalance;
}

class LedgerEntry {
  const LedgerEntry({
    required this.entryId,
    required this.postingId,
    required this.kind,
    required this.amount,
    this.createdOn,
  });

  factory LedgerEntry.fromJson(Map<String, dynamic> json) => LedgerEntry(
    entryId: json['entryId'] as String,
    postingId: json['postingId'] as String? ?? '',
    kind: json['kind'] as String? ?? '',
    amount: _amount(json['amount']),
    createdOn: _date(json['createdOn']),
  );

  final String entryId;
  final String postingId;
  final String kind;

  /// Signed: credits are positive, debits negative.
  final int amount;
  final DateTime? createdOn;

  /// `TransferIn` → `Transfer in`.
  String get label => kind.replaceAllMapped(RegExp(r'(?<=[a-z])([A-Z])'), (m) => ' ${m[1]!.toLowerCase()}');
}

/// The answer to a top-up request (`202`): the top-up is stored `Pending` and the card is charged asynchronously
/// (Wallet asks the card gateway in Partners through Kafka). Follow it with `WalletApi.topUpStatus`.
class TopUpAccepted {
  const TopUpAccepted({required this.topUpId, required this.status, required this.replayed});

  factory TopUpAccepted.fromJson(Map<String, dynamic> json, {required bool replayed}) => TopUpAccepted(
    topUpId: json['topUpId'] as String,
    status: json['status'] as String? ?? 'Pending',
    replayed: replayed,
  );

  final String topUpId;
  final String status;

  /// The server had already run this request (same `Idempotency-Key`) and sent back the first answer.
  final bool replayed;
}

/// A top-up (`GET /api/top-ups/{id}`): `Pending` → `Completed` | `Declined`. The balance changes only when Completed.
class TopUp {
  const TopUp({
    required this.topUpId,
    required this.walletId,
    required this.amount,
    required this.status,
    this.declineReason,
    this.updatedOn,
  });

  factory TopUp.fromJson(Map<String, dynamic> json) => TopUp(
    topUpId: json['topUpId'] as String,
    walletId: json['walletId'] as String? ?? '',
    amount: _amount(json['amount']),
    status: json['status'] as String? ?? 'Pending',
    declineReason: json['declineReason'] as String?,
    updatedOn: _date(json['updatedOn']),
  );

  final String topUpId;
  final String walletId;
  final int amount;
  final String status;
  final String? declineReason;
  final DateTime? updatedOn;

  OperationStatus get outcome => switch (status) {
    'Completed' => OperationStatus.completed,
    'Declined' => OperationStatus.failed,
    _ => OperationStatus.inProgress,
  };
}

/// The most one transfer may move: Screening rejects a larger one (`amount-over-limit`) and the hold is released.
/// ৳50,000.00 in minor units, the same limit the web client shows.
const transferLimitMinorUnits = 5000000;

/// Where a top-up, transfer or withdrawal stands.
enum OperationStatus {
  inProgress,
  completed,
  failed;

  bool get isFinal => this != inProgress;
}

/// A P2P transfer (`GET /api/transfers/{id}`): `Screening` → `Completed` | `Rejected`.
class Transfer {
  const Transfer({
    required this.transferId,
    required this.fromWalletId,
    required this.toWalletId,
    required this.amount,
    required this.status,
    this.rejectionReason,
    this.createdOn,
    this.updatedOn,
  });

  factory Transfer.fromJson(Map<String, dynamic> json) => Transfer(
    transferId: json['transferId'] as String,
    fromWalletId: json['fromWalletId'] as String? ?? '',
    toWalletId: json['toWalletId'] as String? ?? '',
    amount: _amount(json['amount']),
    status: json['status'] as String? ?? 'Screening',
    rejectionReason: json['rejectionReason'] as String?,
    createdOn: _date(json['createdOn']),
    updatedOn: _date(json['updatedOn']),
  );

  final String transferId;
  final String fromWalletId;
  final String toWalletId;
  final int amount;
  final String status;
  final String? rejectionReason;
  final DateTime? createdOn;
  final DateTime? updatedOn;

  /// In a wallet's history (`GET /api/wallets/{id}/transfers`, sent and received): whether [walletId] sent it.
  bool isSentFrom(String walletId) => fromWalletId == walletId;

  OperationStatus get outcome => switch (status) {
    'Completed' => OperationStatus.completed,
    'Rejected' => OperationStatus.failed,
    _ => OperationStatus.inProgress,
  };
}

/// A withdrawal to a bank account (`GET /api/withdrawals/{id}`): `PayoutPending` → `Completed` | `Failed`.
class Withdrawal {
  const Withdrawal({
    required this.withdrawalId,
    required this.walletId,
    required this.amount,
    required this.status,
    this.failureReason,
    this.createdOn,
    this.updatedOn,
  });

  factory Withdrawal.fromJson(Map<String, dynamic> json) => Withdrawal(
    withdrawalId: json['withdrawalId'] as String,
    walletId: json['walletId'] as String? ?? '',
    amount: _amount(json['amount']),
    status: json['status'] as String? ?? 'PayoutPending',
    failureReason: json['failureReason'] as String?,
    createdOn: _date(json['createdOn']),
    updatedOn: _date(json['updatedOn']),
  );

  final String withdrawalId;
  final String walletId;
  final int amount;
  final String status;
  final String? failureReason;
  final DateTime? createdOn;
  final DateTime? updatedOn;

  OperationStatus get outcome => switch (status) {
    'Completed' => OperationStatus.completed,
    'Failed' => OperationStatus.failed,
    _ => OperationStatus.inProgress,
  };
}
