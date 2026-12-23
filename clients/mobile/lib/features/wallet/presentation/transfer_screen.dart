import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/idempotency/idempotency_keys.dart';
import '../../../core/money/money.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/shell.dart';
import '../../../core/ui/theme.dart';
import '../domain/wallet_models.dart';
import '../domain/wallet_sagas.dart';
import 'amount_field.dart';
import 'confirm_dialog.dart';
import 'operation_status_screen.dart';
import 'route_preview.dart';

/// Cases 4–5: send money to another customer's wallet. The transfer is screened before it is posted; one over the
/// ৳50,000 limit is rejected by screening. The user confirms the amount and the recipient before it is sent.
class TransferScreen extends ConsumerStatefulWidget {
  const TransferScreen({super.key, required this.fromWallet});

  final Wallet fromWallet;

  @override
  ConsumerState<TransferScreen> createState() => _TransferScreenState();
}

enum _RecipientBy { customerId, walletId }

class _TransferScreenState extends ConsumerState<TransferScreen> {
  final _formKey = GlobalKey<FormState>();
  final _recipient = TextEditingController();
  final _amount = TextEditingController();
  final _keys = IdempotencyKeys();
  var _by = _RecipientBy.customerId;
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _recipient.dispose();
    _amount.dispose();
    super.dispose();
  }

  Future<String> _recipientWalletId(String recipient) async {
    if (_by == _RecipientBy.walletId) return recipient;
    final wallet = await ref.read(walletApiProvider).walletOfCustomer(recipient);
    if (wallet == null) {
      throw const ApiException(404, detail: 'That customer has no wallet yet.');
    }
    return wallet.walletId;
  }

  Future<void> _submit() async {
    if (!_formKey.currentState!.validate()) return;
    final amount = parseTaka(_amount.text)!;
    final recipient = _recipient.text.trim();
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final toWalletId = await _recipientWalletId(recipient);
      if (toWalletId == widget.fromWallet.walletId) {
        throw const ApiException(400, detail: 'You cannot send money to your own wallet.');
      }
      if (!mounted) return;
      final confirmed = await confirmOperation(
        context,
        title: 'Send ${formatTaka(amount)}?',
        details: [
          detail('Amount', formatTaka(amount)),
          machineDetail(_by == _RecipientBy.customerId ? 'To customer' : 'To wallet', recipient),
          if (_by == _RecipientBy.customerId) machineDetail('Their wallet', toWalletId),
        ],
        warning: amount > transferLimitMinorUnits
            ? 'This is over the ${formatTaka(transferLimitMinorUnits)} limit per transfer: screening will reject it '
                  'and the money on hold is released.'
            : null,
        action: 'Send',
      );
      if (!confirmed) return;
      final api = ref.read(walletApiProvider);
      final transferId = await _keys.run(
        (toWalletId, amount),
        (key) => api.startTransfer(
          fromWalletId: widget.fromWallet.walletId,
          toWalletId: toWalletId,
          amount: amount,
          idempotencyKey: key,
        ),
      );
      if (!mounted) return;
      await Navigator.of(context).pushReplacement(
        MaterialPageRoute<void>(builder: (_) => OperationStatusScreen.transfer(transferId: transferId)),
      );
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.isConflict ? 'Not enough money available.' : e.message);
    } on Object catch (e) {
      if (mounted) setState(() => _error = describeError(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return WalletScaffold(
      appBar: const WalletAppBar(),
      body: Form(
        key: _formKey,
        child: BandedScroll(
          maxWidth: maxFormWidth,
          header: BandHeading(
            'Send money',
            subtitle:
                'Up to ${formatTaka(transferLimitMinorUnits)} per transfer. Every transfer is screened before it is '
                'posted; the amount is on hold meanwhile.',
            subtitleKey: const Key('transferLimit'),
          ),
          lead: const RoutePreview(
            saga: plannedTransfer,
            title: 'Transfer route',
            note: 'A rejection by screening releases the hold.',
          ),
          children: [
            const SizedBox(height: 16),
            Panel(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  SegmentedButton<_RecipientBy>(
                    showSelectedIcon: false,
                    segments: const [
                      ButtonSegment(value: _RecipientBy.customerId, label: Text('Customer id')),
                      ButtonSegment(value: _RecipientBy.walletId, label: Text('Wallet id')),
                    ],
                    selected: {_by},
                    onSelectionChanged: (s) => setState(() => _by = s.first),
                  ),
                  const SizedBox(height: 16),
                  TextFormField(
                    key: const Key('recipient'),
                    controller: _recipient,
                    decoration: InputDecoration(
                      labelText: _by == _RecipientBy.customerId ? "Recipient's customer id" : "Recipient's wallet id",
                    ),
                    autocorrect: false,
                    enableSuggestions: false,
                    style: WalletText.mono.copyWith(fontSize: 16, color: context.colors.fg),
                    validator: (v) => (v?.trim().isEmpty ?? true) ? 'Required.' : null,
                  ),
                  const SizedBox(height: 16),
                  AmountField(controller: _amount, maxMinorUnits: widget.fromWallet.availableBalance),
                  if (_error != null) ...[const SizedBox(height: 16), FormError(_error!)],
                  const SizedBox(height: 24),
                  FilledButton(
                    key: const Key('submit'),
                    onPressed: _busy ? null : _submit,
                    child: Text(_error == null ? 'Send' : 'Try again'),
                  ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}
