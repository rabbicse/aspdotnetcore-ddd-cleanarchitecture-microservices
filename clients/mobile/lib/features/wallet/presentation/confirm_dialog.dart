import 'package:flutter/material.dart';

import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/theme.dart';

/// One line of the confirmation: a label over its value. Machine strings (ids, bank references) are [mono], read
/// character by character like everywhere else in the app.
typedef ConfirmDetail = (String label, String value, {bool mono});

/// A plain-text detail (an amount, a name).
ConfirmDetail detail(String label, String value) => (label, value, mono: false);

/// A machine-string detail (an id, a bank reference), set in the mono face.
ConfirmDetail machineDetail(String label, String value) => (label, value, mono: true);

/// Asks the user to check a money movement before it is sent; `true` only when they confirm.
Future<bool> confirmOperation(
  BuildContext context, {
  required String title,
  required List<ConfirmDetail> details,
  required String action,
  String? warning,
}) async {
  final confirmed = await showDialog<bool>(
    context: context,
    builder: (context) {
      final theme = Theme.of(context);
      return AlertDialog(
        title: Text(title),
        content: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              for (final (label, value, :mono) in details) ...[
                Semantics(
                  label: label,
                  child: ExcludeSemantics(child: Text(label, style: WalletText.label)),
                ),
                const SizedBox(height: 4),
                Text(
                  value,
                  style: mono
                      ? WalletText.mono.copyWith(fontSize: 15, color: context.colors.fg)
                      : theme.textTheme.titleMedium,
                ),
                const SizedBox(height: 14),
              ],
              if (warning != null)
                ServiceAlert(
                  title: 'Over the limit',
                  children: [
                    Text(
                      warning,
                      key: const Key('confirmWarning'),
                      style: theme.textTheme.bodyMedium?.copyWith(color: context.colors.fg),
                    ),
                  ],
                ),
            ],
          ),
        ),
        actions: [
          TextButton(
            key: const Key('cancel'),
            onPressed: () => Navigator.pop(context, false),
            child: const Text('Cancel'),
          ),
          FilledButton(key: const Key('confirm'), onPressed: () => Navigator.pop(context, true), child: Text(action)),
        ],
      );
    },
  );
  return confirmed ?? false;
}
