import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../../../core/money/money.dart';
import '../../../core/ui/theme.dart';

/// A taka amount input; the parsed value (minor units) comes from [parseTaka] on the controller's text.
class AmountField extends StatelessWidget {
  const AmountField({super.key, required this.controller, this.maxMinorUnits});

  final TextEditingController controller;

  /// When set, amounts above it are refused (e.g. the available balance).
  final int? maxMinorUnits;

  @override
  Widget build(BuildContext context) {
    return TextFormField(
      key: const Key('amount'),
      controller: controller,
      autofocus: true,
      style: Theme.of(context).textTheme.headlineMedium,
      decoration: InputDecoration(
        labelText: 'Amount',
        prefixText: '৳ ',
        prefixStyle: Theme.of(context).textTheme.headlineMedium?.copyWith(color: context.colors.muted),
        helperText: maxMinorUnits == null ? null : 'Available ${formatTaka(maxMinorUnits!)}',
      ),
      keyboardType: const TextInputType.numberWithOptions(decimal: true),
      inputFormatters: [FilteringTextInputFormatter.allow(RegExp(r'[0-9.,]'))],
      validator: (text) {
        final amount = parseTaka(text ?? '');
        if (amount == null) return 'Enter an amount, e.g. 500 or 99.50.';
        if (maxMinorUnits != null && amount > maxMinorUnits!) return 'More than you have available.';
        return null;
      },
    );
  }
}
