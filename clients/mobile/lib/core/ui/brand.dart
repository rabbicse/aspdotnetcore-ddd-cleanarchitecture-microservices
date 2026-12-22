import 'dart:math' as math;

import 'package:flutter/material.dart';

import '../saga/saga.dart';
import 'money_widgets.dart';
import 'theme.dart';

/// The product's name, everywhere it is shown.
const productName = 'Digital Wallet';

/// The mark: a ring where three short lines meet, one in each money colour. Always on the coloured header, so it has
/// one set of colours for both themes.
class WalletMark extends StatelessWidget {
  const WalletMark({super.key, this.size = 28});

  final double size;

  @override
  Widget build(BuildContext context) => ExcludeSemantics(
    child: CustomPaint(size: Size.square(size), painter: _MarkPainter(context.colors.onHeader)),
  );
}

class _MarkPainter extends CustomPainter {
  const _MarkPainter(this.ring);

  final Color ring;

  @override
  void paint(Canvas canvas, Size size) {
    final u = size.shortestSide / 32;
    final c = size.center(Offset.zero);
    void stub(TransitLine line, double angle) {
      final dir = Offset(math.cos(angle), math.sin(angle));
      canvas.drawLine(
        c + dir * (8.5 * u),
        c + dir * (14 * u),
        Paint()
          ..color = WalletColors.dark.line(line)
          ..strokeWidth = 4 * u
          ..strokeCap = StrokeCap.round,
      );
    }

    stub(TransitLine.moneyIn, math.pi);
    stub(TransitLine.transfer, -math.pi / 4);
    stub(TransitLine.withdrawal, math.pi / 4);
    canvas.drawCircle(
      c,
      6 * u,
      Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = 4 * u
        ..color = ring,
    );
  }

  @override
  bool shouldRepaint(_MarkPainter oldDelegate) => oldDelegate.ring != ring;
}

/// The mark and the name, for the top bar and the sign-in screen. On a narrow bar it shrinks rather than being cut.
class Wordmark extends StatelessWidget {
  const Wordmark({super.key, this.large = false});

  final bool large;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Semantics(
      header: true,
      label: productName,
      child: ExcludeSemantics(
        child: FittedBox(
          fit: BoxFit.scaleDown,
          child: Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              WalletMark(size: large ? 44 : 30),
              SizedBox(width: large ? 12 : 9),
              Text(
                productName,
                style: (large ? theme.textTheme.headlineLarge : theme.textTheme.titleLarge)?.copyWith(
                  color: context.colors.onHeader,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// The three kinds of money as tiles, on the sign-in screen. Decoration: the line under it says the same.
class MoneyTrio extends StatelessWidget {
  const MoneyTrio({super.key});

  static const _lines = [TransitLine.moneyIn, TransitLine.transfer, TransitLine.withdrawal];

  @override
  Widget build(BuildContext context) => Row(
    mainAxisAlignment: MainAxisAlignment.center,
    children: [
      for (final line in _lines)
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 6),
          child: IconChip(line: line, size: 52),
        ),
    ],
  );
}
