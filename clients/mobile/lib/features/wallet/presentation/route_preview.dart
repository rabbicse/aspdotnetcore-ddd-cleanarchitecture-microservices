import 'package:flutter/material.dart';

import '../../../core/saga/saga.dart';
import '../../../core/ui/money_widgets.dart';
import '../../../core/ui/saga_line.dart';
import '../../../core/ui/theme.dart';

/// The route the money will take, shown on a form before anything is sent: a card in the money's colour.
class RoutePreview extends StatelessWidget {
  const RoutePreview({super.key, required this.saga, required this.title, this.note});

  final SagaState saga;
  final String title;
  final String? note;

  @override
  Widget build(BuildContext context) {
    final text = Theme.of(context).textTheme;
    return MoneyCard(
      line: saga.line,
      top: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(title, style: text.titleMedium?.copyWith(color: context.colors.tile(saga.line).ink)),
          if (note != null) ...[const SizedBox(height: 4), Text(note!)],
        ],
      ),
      child: SagaLine(saga: saga),
    );
  }
}
