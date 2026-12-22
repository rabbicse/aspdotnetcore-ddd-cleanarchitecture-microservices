import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/idempotency/idempotency_keys.dart';
import '../../../core/money/money.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/shell.dart';
import '../application/wallet_providers.dart';
import '../domain/wallet_models.dart';
import '../domain/wallet_sagas.dart';
import 'amount_field.dart';
import 'route_preview.dart';

/// Case 3: top up from the (fake) card. The request answers `202`; the screen polls the top-up until the card
/// gateway's answer is applied, for at most 30 seconds. Safe to retry: the same amount reuses its `Idempotency-Key`.
///
/// The accepted top-up's id is kept on the device (`PendingTopUps`) until it is final, so one still processing when
/// the screen stops waiting (or is left) shows on the wallet tab as "Processing" and can be followed from there.
class TopUpScreen extends ConsumerStatefulWidget {
  const TopUpScreen({super.key, required this.walletId});

  final String walletId;

  @override
  ConsumerState<TopUpScreen> createState() => _TopUpScreenState();
}

class _TopUpScreenState extends ConsumerState<TopUpScreen> {
  final _formKey = GlobalKey<FormState>();
  final _amount = TextEditingController();
  final _keys = IdempotencyKeys();
  static const _answerTimeout = Duration(seconds: 30);
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _amount.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (!_formKey.currentState!.validate()) return;
    final amount = parseTaka(_amount.text)!;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final result = await _keys.run((
        widget.walletId,
        amount,
      ), (key) => ref.read(walletApiProvider).topUp(widget.walletId, amount: amount, idempotencyKey: key));
      final pending = ref.read(pendingTopUpsStoreProvider);
      await pending.add(widget.walletId, result.topUpId);
      final topUp = await _waitForAnswer(result.topUpId);
      if (topUp.outcome.isFinal) await pending.remove(widget.walletId, result.topUpId);
      if (!mounted) return;
      switch (topUp.outcome) {
        case OperationStatus.completed:
          showMessage(
            context,
            result.replayed
                ? 'Already topped up ${formatTaka(topUp.amount)}; nothing was charged twice.'
                : 'Topped up ${formatTaka(topUp.amount)}.',
          );
          await Navigator.of(context).maybePop();
        case OperationStatus.failed:
          setState(
            () => _error = 'The card was declined${topUp.declineReason == null ? '' : ' (${topUp.declineReason})'}.',
          );
        case OperationStatus.inProgress:
          showMessage(
            context,
            'Still processing. Follow it on the wallet screen; the balance updates once the card answers.',
          );
          await Navigator.of(context).maybePop();
      }
    } on Object catch (e) {
      if (mounted) setState(() => _error = describeError(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// Polls the top-up until the card gateway's answer has been applied, for at most [_answerTimeout]; returns the
  /// last state read (still `Pending` after the timeout: the top-up goes on server-side).
  Future<TopUp> _waitForAnswer(String topUpId) async {
    final api = ref.read(walletApiProvider);
    final interval = ref.read(appConfigProvider).pollInterval;
    final now = ref.read(clockProvider);
    final deadline = now().add(_answerTimeout);
    while (true) {
      final topUp = await api.topUpStatus(topUpId);
      if (topUp.outcome.isFinal || !mounted || now().add(interval).isAfter(deadline)) return topUp;
      await Future<void>.delayed(interval);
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
          header: const BandHeading('Top up', subtitle: 'Add money from your card.'),
          lead: const RoutePreview(
            saga: plannedTopUp,
            title: 'Top-up route',
            note: 'The card gateway answers over Kafka; the balance changes only once it is credited.',
          ),
          children: [
            const SizedBox(height: 16),
            Panel(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  AmountField(controller: _amount),
                  if (_error != null) ...[const SizedBox(height: 16), FormError(_error!)],
                  const SizedBox(height: 24),
                  FilledButton(
                    key: const Key('submit'),
                    onPressed: _busy ? null : _submit,
                    child: Text(_error == null ? 'Top up' : 'Try again'),
                  ),
                  if (_busy) ...[
                    const SizedBox(height: 14),
                    Text(
                      'Waiting for the card gateway…',
                      textAlign: TextAlign.center,
                      style: Theme.of(context).textTheme.bodySmall,
                    ),
                  ],
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}
