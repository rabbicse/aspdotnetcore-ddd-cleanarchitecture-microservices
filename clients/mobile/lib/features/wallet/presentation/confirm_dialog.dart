import 'package:flutter/material.dart';

import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/theme.dart';

/// Asks the user to check a money movement before it is sent; `true` only when they confirm.
Future<bool> confirmOperation(
  BuildContext context, {
  required String title,
  required List<(String, String)> details,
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
              for (final (label, value) in details) ...[
                Semantics(
                  label: label,
                  child: ExcludeSemantics(child: Text(stationCase(label), style: TransitText.station)),
                ),
                const SizedBox(height: 4),
                Text(value, style: theme.textTheme.titleMedium),
                const SizedBox(height: 14),
              ],
              if (warning != null)
                ServiceAlert(
                  title: 'Over the limit',
                  children: [
                    Text(
                      warning,
                      key: const Key('confirmWarning'),
                      style: theme.textTheme.bodyMedium?.copyWith(color: TransitColors.porcelain),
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
