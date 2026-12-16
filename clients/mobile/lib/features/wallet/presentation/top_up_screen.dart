import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/idempotency/idempotency_keys.dart';
import '../../../core/money/money.dart';
import '../../../core/ui/common_widgets.dart';
import 'amount_field.dart';

/// Case 3: top up from the (fake) card. Safe to retry: the same amount reuses its `Idempotency-Key`.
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
      if (!mounted) return;
      showMessage(
        context,
        result.replayed
            ? 'Already topped up ${formatTaka(result.amount)}; nothing was charged twice.'
            : 'Topped up ${formatTaka(result.amount)}. Balance ${formatTaka(result.balance)}.',
      );
      await Navigator.of(context).maybePop();
    } on Object catch (e) {
      if (mounted) setState(() => _error = describeError(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: const Text('Top up')),
      body: Form(
        key: _formKey,
        child: ListView(
          padding: const EdgeInsets.all(24),
          children: [
            const Text('Add money from your card.'),
            const SizedBox(height: 16),
            AmountField(controller: _amount),
            if (_error != null) ...[
              const SizedBox(height: 16),
              Text(_error!, style: TextStyle(color: Theme.of(context).colorScheme.error)),
            ],
            const SizedBox(height: 24),
            FilledButton(
              key: const Key('submit'),
              onPressed: _busy ? null : _submit,
              child: Text(_error == null ? 'Top up' : 'Try again'),
            ),
          ],
        ),
      ),
    );
  }
}
