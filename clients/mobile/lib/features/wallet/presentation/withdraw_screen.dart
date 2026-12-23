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

/// Case 6: withdraw to a bank account. The (fake) bank pays out asynchronously and sometimes fails. The user confirms
/// the amount and the bank account before it is sent.
class WithdrawScreen extends ConsumerStatefulWidget {
  const WithdrawScreen({super.key, required this.wallet});

  final Wallet wallet;

  @override
  ConsumerState<WithdrawScreen> createState() => _WithdrawScreenState();
}

class _WithdrawScreenState extends ConsumerState<WithdrawScreen> {
  final _formKey = GlobalKey<FormState>();
  final _bankRef = TextEditingController();
  final _amount = TextEditingController();
  final _keys = IdempotencyKeys();
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _bankRef.dispose();
    _amount.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (!_formKey.currentState!.validate()) return;
    final amount = parseTaka(_amount.text)!;
    final bankRef = _bankRef.text.trim();
    final confirmed = await confirmOperation(
      context,
      title: 'Withdraw ${formatTaka(amount)}?',
      details: [detail('Amount', formatTaka(amount)), machineDetail('To bank account', bankRef)],
      action: 'Withdraw',
    );
    if (!confirmed || !mounted) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final withdrawalId = await _keys.run(
        (bankRef, amount),
        (key) => ref
            .read(walletApiProvider)
            .startWithdrawal(
              walletId: widget.wallet.walletId,
              amount: amount,
              bankAccountRef: bankRef,
              idempotencyKey: key,
            ),
      );
      if (!mounted) return;
      await Navigator.of(context).pushReplacement(
        MaterialPageRoute<void>(builder: (_) => OperationStatusScreen.withdrawal(withdrawalId: withdrawalId)),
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
          header: const BandHeading('Withdraw', subtitle: 'Pay out to a bank account.'),
          lead: const RoutePreview(
            saga: plannedWithdrawal,
            title: 'Withdrawal route',
            note: 'The bank is retried with backoff; a failed payout releases the hold.',
          ),
          children: [
            const SizedBox(height: 16),
            Panel(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  TextFormField(
                    key: const Key('bankRef'),
                    controller: _bankRef,
                    decoration: const InputDecoration(
                      labelText: 'Bank account reference',
                      helperText: 'Demo bank: FAIL-… is declined, FLAKY-… succeeds after retries.',
                    ),
                    autocorrect: false,
                    enableSuggestions: false,
                    textCapitalization: TextCapitalization.characters,
                    style: WalletText.mono.copyWith(fontSize: 16, color: context.colors.fg),
                    validator: (v) => (v?.trim().isEmpty ?? true) ? 'Required.' : null,
                  ),
                  const SizedBox(height: 16),
                  AmountField(controller: _amount, maxMinorUnits: widget.wallet.availableBalance),
                  if (_error != null) ...[const SizedBox(height: 16), FormError(_error!)],
                  const SizedBox(height: 24),
                  FilledButton(
                    key: const Key('submit'),
                    onPressed: _busy ? null : _submit,
                    child: Text(_error == null ? 'Withdraw' : 'Try again'),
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
