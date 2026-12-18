import 'package:flutter/material.dart';

import '../../../core/saga/saga.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/saga_line.dart';

/// The route the money will take, shown on a form before anything is sent.
class RoutePreview extends StatelessWidget {
  const RoutePreview({super.key, required this.saga, required this.title, this.note});

  final SagaState saga;
  final String title;
  final String? note;

  @override
  Widget build(BuildContext context) => Panel(
    padding: const EdgeInsets.fromLTRB(16, 14, 16, 16),
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Align(
          alignment: Alignment.centerLeft,
          child: LineChip(line: saga.line, label: title),
        ),
        const SizedBox(height: 14),
        SagaLine(saga: saga),
        if (note != null) ...[const SizedBox(height: 12), Text(note!, style: Theme.of(context).textTheme.bodyMedium)],
      ],
    ),
  );
}
