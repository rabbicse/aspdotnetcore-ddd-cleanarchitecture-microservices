import 'dart:convert';

/// One message from the Realtime service: what changed (type, ids, status), never amounts or names. The app re-reads
/// the resource through the API. `hello` arrives on every (re)connect: pushes sent while disconnected are not
/// replayed, so a `hello` also means "re-read".
class RealtimePush {
  const RealtimePush({
    required this.type,
    this.status,
    this.customerId,
    this.walletId,
    this.senderWalletId,
    this.recipientWalletId,
    this.transferId,
    this.withdrawalId,
  });

  /// Reads a text frame; anything else (binary, not JSON, no `type`) is `null`.
  static RealtimePush? tryParse(Object? data) {
    if (data is! String) return null;
    try {
      final Object? value = jsonDecode(data);
      if (value is! Map<String, dynamic>) return null;
      final type = value['type'];
      if (type is! String) return null;
      String? text(String key) => value[key] is String ? value[key] as String : null;
      return RealtimePush(
        type: type,
        status: text('status'),
        customerId: text('customerId'),
        walletId: text('walletId'),
        senderWalletId: text('senderWalletId'),
        recipientWalletId: text('recipientWalletId'),
        transferId: text('transferId'),
        withdrawalId: text('withdrawalId'),
      );
    } on FormatException {
      return null;
    }
  }

  /// `hello`, or the event name without its version, e.g. `wallet.topped-up`.
  final String type;
  final String? status;
  final String? customerId;
  final String? walletId;
  final String? senderWalletId;
  final String? recipientWalletId;
  final String? transferId;
  final String? withdrawalId;

  bool get isHello => type == 'hello';

  /// Whether the push is about [walletId] or [customerId] (a `hello` always is).
  bool concerns({String? walletId, String? customerId}) {
    if (isHello) return true;
    final wallet = walletId?.toLowerCase();
    final customer = customerId?.toLowerCase();
    final wallets = [this.walletId, senderWalletId, recipientWalletId].map((id) => id?.toLowerCase());
    return (wallet != null && wallets.contains(wallet)) ||
        (customer != null && this.customerId?.toLowerCase() == customer);
  }
}
