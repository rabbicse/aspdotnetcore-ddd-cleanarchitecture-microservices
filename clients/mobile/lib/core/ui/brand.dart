import 'dart:math' as math;

import 'package:flutter/material.dart';

import '../saga/saga.dart';
import 'theme.dart';

/// The product's name, everywhere it is shown.
const productName = 'Digital Wallet';

/// The interchange mark: a porcelain ring where four short line stubs meet, at 45 and 90 degrees (identity north,
/// money in west, transfer north-east, withdrawal south).
class InterchangeMark extends StatelessWidget {
  const InterchangeMark({super.key, this.size = 28});

  final double size;

  @override
  Widget build(BuildContext context) => ExcludeSemantics(
    child: CustomPaint(size: Size.square(size), painter: const _InterchangePainter()),
  );
}

class _InterchangePainter extends CustomPainter {
  const _InterchangePainter();

  @override
  void paint(Canvas canvas, Size size) {
    final c = size.center(Offset.zero);
    final r = size.shortestSide / 2;
    final stroke = math.max(2.0, r * 0.2);
    final ring = r * 0.42;
    void stub(TransitLine line, double angle) {
      final dir = Offset(math.cos(angle), math.sin(angle));
      canvas.drawLine(
        c + dir * (ring + stroke * 0.2),
        c + dir * (r - stroke / 2),
        Paint()
          ..color = TransitColors.ink(line)
          ..strokeWidth = stroke
          ..strokeCap = StrokeCap.butt,
      );
    }

    stub(TransitLine.identity, -math.pi / 2);
    stub(TransitLine.moneyIn, math.pi);
    stub(TransitLine.transfer, -math.pi / 4);
    stub(TransitLine.withdrawal, math.pi / 2);
    canvas
      ..drawCircle(c, ring, Paint()..color = TransitColors.page)
      ..drawCircle(
        c,
        ring,
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = stroke * 0.9
          ..color = TransitColors.porcelain,
      );
  }

  @override
  bool shouldRepaint(_InterchangePainter oldDelegate) => false;
}

/// The mark and the name, for the top bar and the sign-in screen.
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
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            InterchangeMark(size: large ? 40 : 26),
            SizedBox(width: large ? 12 : 10),
            Text(
              productName,
              style: (large ? theme.textTheme.headlineMedium : theme.textTheme.titleLarge)?.copyWith(
                fontWeight: FontWeight.w700,
                letterSpacing: large ? -0.3 : 0,
              ),
            ),
          ],
        ),
      ),
    );
  }
}

/// The network, drawn once on the sign-in screen: the four lines meeting at the interchange, bending only at 45 and
/// 90 degrees. Decoration: hidden from screen readers.
class NetworkMap extends StatelessWidget {
  const NetworkMap({super.key, this.height = 140});

  final double height;

  @override
  Widget build(BuildContext context) => ExcludeSemantics(
    child: SizedBox(
      height: height,
      width: double.infinity,
      child: CustomPaint(painter: _NetworkPainter(MediaQuery.textScalerOf(context).clamp(maxScaleFactor: 1.2))),
    ),
  );
}

class _NetworkPainter extends CustomPainter {
  const _NetworkPainter(this.textScaler);

  final TextScaler textScaler;

  @override
  void paint(Canvas canvas, Size size) {
    final w = size.width;
    final h = size.height;
    final c = Offset(w / 2, h / 2);
    final d = h * 0.3;
    Paint ink(TransitLine line) => Paint()
      ..color = TransitColors.ink(line)
      ..strokeWidth = 5
      ..style = PaintingStyle.stroke
      ..strokeCap = StrokeCap.round
      ..strokeJoin = StrokeJoin.round;
    Path path(List<Offset> points) {
      final p = Path()..moveTo(points.first.dx, points.first.dy);
      for (final point in points.skip(1)) {
        p.lineTo(point.dx, point.dy);
      }
      return p;
    }

    final lines = <TransitLine, List<Offset>>{
      TransitLine.identity: [
        Offset(c.dx - d * 1.6, 6),
        Offset(c.dx - d * 1.6, c.dy - d),
        Offset(c.dx - d, c.dy - d),
        c,
      ],
      TransitLine.moneyIn: [Offset(8, c.dy), c],
      TransitLine.transfer: [c, Offset(c.dx + d, c.dy - d), Offset(w - 8, c.dy - d)],
      TransitLine.withdrawal: [c, Offset(c.dx + d, c.dy + d), Offset(w - 8, c.dy + d)],
    };
    for (final MapEntry(key: line, value: points) in lines.entries) {
      canvas.drawPath(path(points), ink(line));
    }

    void station(Offset at) => canvas
      ..drawCircle(at, 6, Paint()..color = TransitColors.page)
      ..drawCircle(at, 4, Paint()..color = TransitColors.porcelain);
    station(Offset(c.dx - d * 1.6, 6));
    station(Offset(8, c.dy));
    station(Offset(c.dx - d * 2.2, c.dy));
    station(Offset(w - 8, c.dy - d));
    station(Offset(w - 8, c.dy + d));
    station(Offset(c.dx + d * 2.2, c.dy - d));

    canvas
      ..drawCircle(c, 13, Paint()..color = TransitColors.page)
      ..drawCircle(
        c,
        13,
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = 4
          ..color = TransitColors.porcelain,
      );

    void label(String text, Offset at, {bool alignRight = false}) {
      final painter = TextPainter(
        text: TextSpan(
          text: text,
          style: TransitText.station.copyWith(color: TransitColors.porcelain),
        ),
        textDirection: TextDirection.ltr,
        textScaler: textScaler,
      )..layout();
      painter.paint(canvas, Offset(alignRight ? at.dx - painter.width : at.dx, at.dy - painter.height / 2));
    }

    label('IDENTITY', Offset(c.dx - d * 1.6 + 12, 8));
    label('TOP UP', Offset(8, c.dy - 16));
    label('SEND', Offset(w - 8, c.dy - d - 16), alignRight: true);
    label('WITHDRAW', Offset(w - 8, c.dy + d + 16), alignRight: true);
  }

  @override
  bool shouldRepaint(_NetworkPainter oldDelegate) => oldDelegate.textScaler != textScaler;
}
