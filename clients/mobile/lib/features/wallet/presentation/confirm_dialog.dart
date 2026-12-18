import 'package:flutter/material.dart';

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
        content: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            for (final (label, value) in details) ...[
              Text(label, style: theme.textTheme.labelMedium),
              Text(value, style: theme.textTheme.bodyLarge),
              const SizedBox(height: 8),
            ],
            if (warning != null)
              Text(
                warning,
                key: const Key('confirmWarning'),
                style: TextStyle(color: theme.colorScheme.error),
              ),
          ],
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
