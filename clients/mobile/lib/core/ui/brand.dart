import 'package:flutter/material.dart';

import '../saga/saga.dart';
import 'money_widgets.dart';
import 'theme.dart';

/// The product's name, everywhere it is shown.
const productName = 'Digital Wallet';

/// The mark: one wallet, four kinds of money. A ring where four short strokes meet, one per money colour (in from the
/// left, identity from the top, out to the upper right, bank to the lower right), drawn on web's 32-unit grid. Always on
/// the coloured header, so it has one set of colours for both themes: the bright shell colours (the dark theme's money
/// text, #5FE3B0, #C9AEFF, #FFC864, #8EC2FF) around a ring in `onHeader`.
class WalletMark extends StatelessWidget {
  const WalletMark({super.key, this.size = 28});

  final double size;

  @override
  Widget build(BuildContext context) => ExcludeSemantics(
    child: CustomPaint(size: Size.square(size), painter: MarkPainter(context.colors.onHeader)),
  );
}

/// Paints [WalletMark]; public so a test can check its strokes.
class MarkPainter extends CustomPainter {
  const MarkPainter(this.ring);

  final Color ring;

  /// Each stroke on the 32-unit grid, from its inner end to its outer end.
  static const strokes = <(TransitLine, Offset, Offset)>[
    (TransitLine.moneyIn, Offset(9, 16), Offset(2.5, 16)),
    (TransitLine.identity, Offset(16, 9), Offset(16, 2.5)),
    (TransitLine.transfer, Offset(21, 11), Offset(26.3, 5.7)),
    (TransitLine.withdrawal, Offset(21, 21), Offset(26.3, 26.3)),
  ];

  @override
  void paint(Canvas canvas, Size size) {
    final u = size.shortestSide / 32;
    final origin = size.center(Offset.zero) - const Offset(16, 16) * u;
    for (final (line, from, to) in strokes) {
      canvas.drawLine(
        origin + from * u,
        origin + to * u,
        Paint()
          ..color = WalletColors.dark.text(line)
          ..strokeWidth = 3.6 * u
          ..strokeCap = StrokeCap.round,
      );
    }
    canvas.drawCircle(
      origin + const Offset(16, 16) * u,
      5.8 * u,
      Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = 3.4 * u
        ..color = ring,
    );
  }

  @override
  bool shouldRepaint(MarkPainter oldDelegate) => oldDelegate.ring != ring;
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
