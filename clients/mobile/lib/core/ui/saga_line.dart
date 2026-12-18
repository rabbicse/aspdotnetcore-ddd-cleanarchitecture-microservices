import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

import '../saga/saga.dart';
import 'theme.dart';

/// The signature: an operation drawn as a transit line with its stations.
///
/// The current station is a porcelain ring with a gentle pulse (a few beats after each change, then still). When the
/// state moves on, a train dot travels the segment to the next station (220 ms, exponential ease-out) and the station
/// fills. A suspension draws the terminus in scarlet and, when the saga compensates (a hold given back), a dashed
/// scarlet branch to the `Released` station. With animations off (`MediaQuery.disableAnimations`) nothing travels or
/// pulses: the stations fill at once.
///
/// [compact] is the small form for history rows: no labels, no motion.
class SagaLine extends StatefulWidget {
  const SagaLine({super.key, required this.saga, this.compact = false});

  final SagaState saga;
  final bool compact;

  @override
  State<SagaLine> createState() => _SagaLineState();
}

class _SagaLineState extends State<SagaLine> with TickerProviderStateMixin {
  static const _travelDuration = Duration(milliseconds: 220);
  static const _pulseDuration = Duration(milliseconds: 1600);

  /// Beats after each change; a finite pulse never keeps the frame clock running for ever.
  static const _pulseBeats = 6;

  late final AnimationController _travel = AnimationController(vsync: this, duration: _travelDuration, value: 1);
  late final AnimationController _pulse = AnimationController(vsync: this, duration: _pulseDuration, value: 1);
  late double _from = widget.saga.current.toDouble();
  int _beats = 0;
  bool _started = false;
  bool _reduceMotion = false;

  bool get _animates => !widget.compact && !_reduceMotion;

  @override
  void initState() {
    super.initState();
    _pulse.addStatusListener((status) {
      if (status == AnimationStatus.completed && mounted && _shouldPulse && ++_beats < _pulseBeats) {
        _pulse.forward(from: 0);
      }
    });
  }

  bool get _shouldPulse => _animates && !widget.saga.isFinal && widget.saga.current >= 0;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final reduce = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    if (reduce != _reduceMotion) {
      _reduceMotion = reduce;
      if (reduce) {
        _travel.value = 1;
        _pulse.value = 1;
      }
    }
    if (!_started) {
      _started = true;
      _startPulse();
    }
  }

  @override
  void didUpdateWidget(SagaLine oldWidget) {
    super.didUpdateWidget(oldWidget);
    final before = oldWidget.saga;
    final now = widget.saga;
    if (before == now) return;
    if (_animates && now.current > before.current && before.current >= 0) {
      _from = _progress;
      _travel.forward(from: 0);
    } else {
      _from = now.current.toDouble();
      _travel.value = 1;
    }
    _startPulse();
  }

  void _startPulse() {
    if (!_shouldPulse) {
      _pulse.value = 1;
      return;
    }
    if (_pulse.isAnimating) return;
    _beats = 0;
    _pulse.forward(from: 0);
  }

  double get _progress {
    final to = widget.saga.current.toDouble();
    if (_travel.value >= 1) return to;
    return ui.lerpDouble(_from, to, Curves.easeOutExpo.transform(_travel.value))!;
  }

  @override
  void dispose() {
    _travel.dispose();
    _pulse.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final saga = widget.saga;
    final textScaler = MediaQuery.textScalerOf(context);
    return Semantics(
      container: true,
      label: saga.describe(),
      child: ExcludeSemantics(
        child: AnimatedBuilder(
          animation: Listenable.merge([_travel, _pulse]),
          builder: (context, _) => LayoutBuilder(
            builder: (context, constraints) {
              final width = constraints.maxWidth.isFinite ? constraints.maxWidth : 320.0;
              final painter = _SagaPainter(
                saga: saga,
                progress: _progress,
                travelling: _travel.value < 1,
                pulse: _shouldPulse ? _pulse.value : 1,
                compact: widget.compact,
                textScaler: textScaler,
              );
              return CustomPaint(size: Size(width, painter.heightFor(width)), painter: painter);
            },
          ),
        ),
      ),
    );
  }
}

class _SagaPainter extends CustomPainter {
  _SagaPainter({
    required this.saga,
    required this.progress,
    required this.travelling,
    required this.pulse,
    required this.compact,
    required this.textScaler,
  });

  final SagaState saga;
  final double progress;
  final bool travelling;
  final double pulse;
  final bool compact;
  final TextScaler textScaler;

  Color get _ink => TransitColors.ink(saga.line);
  bool get _suspended => saga.outcome == SagaOutcome.suspended;
  bool get _hasBranch => _suspended && saga.branch != null;

  double get _pad => compact ? 5 : 10;
  double get _branchSpan => compact ? 24 : 68;
  double get _branchDrop => compact ? 7 : 22;

  /// Labels above the line, one or two lines each.
  late final List<TextPainter> _labels = compact
      ? const []
      : [for (var i = 0; i < saga.stations.length; i++) _label(saga.stations[i], _labelColor(i), i == saga.current)];

  late final TextPainter? _branchLabel = compact || !_hasBranch
      ? null
      : _label(saga.branch!, TransitColors.porcelain, false);

  TextPainter _label(String text, Color color, bool strong) => TextPainter(
    text: TextSpan(
      text: stationCase(text),
      style: TransitText.station.copyWith(
        color: color,
        fontSize: 10.5,
        letterSpacing: 1.0,
        fontWeight: strong ? FontWeight.w700 : FontWeight.w600,
      ),
    ),
    textDirection: TextDirection.ltr,
    textAlign: TextAlign.center,
    textScaler: textScaler.clamp(maxScaleFactor: 1.3),
    maxLines: 2,
  );

  Color _labelColor(int i) {
    if (_suspended && i == saga.stations.length - 1) return TransitColors.scarletText;
    if (i == saga.current) return TransitColors.porcelain;
    if (i < saga.current) return TransitColors.muted;
    return TransitColors.faint;
  }

  List<double> _xs(double width) {
    final n = saga.stations.length;
    final left = _pad;
    final right = width - _pad - (_hasBranch ? _branchSpan : 0);
    return [for (var i = 0; i < n; i++) n == 1 ? left : left + (right - left) * i / (n - 1)];
  }

  double _labelWidth(double width) {
    final xs = _xs(width);
    final gap = xs.length > 1 ? xs[1] - xs[0] : width;
    return math.max(40.0, gap - 6);
  }

  /// Lays [label] out in [maxWidth], but never narrower than its longest word: a name wraps between words only.
  static TextPainter _fit(TextPainter label, double maxWidth) {
    label.layout();
    return label..layout(maxWidth: math.max(maxWidth, label.minIntrinsicWidth.ceilToDouble()));
  }

  double _laidOutFor = -1;
  List<double> _lefts = const [];

  /// The clear space kept between two neighbouring station names.
  static const _labelGap = 12.0;

  /// Lays the labels out for [width]; when long names would crowd their neighbours, all of them step down a size
  /// (to 80% at most) rather than break inside a word, and then any that still crowd are nudged apart.
  void _layoutLabels(double width) {
    if (_laidOutFor == width) return;
    _laidOutFor = width;
    final xs = _xs(width);
    final w = _labelWidth(width);
    final base = textScaler.clamp(maxScaleFactor: 1.3).scale(10.5) / 10.5;
    for (var factor = 1.0; ; factor -= 0.05) {
      for (final label in _labels) {
        label.textScaler = TextScaler.linear(base * factor);
        _fit(label, w);
      }
      _lefts = _placeLabels(xs, width);
      if (factor <= 0.8 || !_labelsCrowd(xs, width)) return;
    }
  }

  bool _labelsCrowd(List<double> xs, double width) {
    for (var i = 1; i < _labels.length; i++) {
      if (_labelLeft(i - 1, xs, width) + _labels[i - 1].width + _labelGap > _labelLeft(i, xs, width)) return true;
    }
    return false;
  }

  /// Where each label goes: its natural place, then pushed right past its left neighbour, then pulled back inside
  /// the width (and left of its right neighbour), so neighbours keep [_labelGap] whenever the names fit at all.
  List<double> _placeLabels(List<double> xs, double width) {
    final n = _labels.length;
    final lefts = [for (var i = 0; i < n; i++) _labelLeft(i, xs, width)];
    for (var i = 1; i < n; i++) {
      lefts[i] = math.max(lefts[i], lefts[i - 1] + _labels[i - 1].width + _labelGap);
    }
    for (var i = n - 1; i >= 0; i--) {
      final limit = i == n - 1 ? width : lefts[i + 1] - _labelGap;
      lefts[i] = math.max(0.0, math.min(lefts[i], limit - _labels[i].width));
    }
    return lefts;
  }

  /// The first label starts at its station, the last ends at it (unless a branch follows), the others are centred.
  double _labelLeft(int i, List<double> xs, double width) {
    final label = _labels[i];
    final last = _labels.length - 1;
    final dx = switch (i) {
      0 => math.max(0.0, xs[i] - 10),
      _ when i == last && !_hasBranch => math.min(width, xs[i] + 10) - label.width,
      _ => xs[i] - label.width / 2,
    };
    return dx.clamp(0.0, math.max(0.0, width - label.width));
  }

  double _lineY(double width) {
    if (compact) return 7;
    _layoutLabels(width);
    var tallest = 0.0;
    for (final label in _labels) {
      tallest = math.max(tallest, label.height);
    }
    return tallest + 16;
  }

  double heightFor(double width) {
    if (compact) return _hasBranch ? 19 : 14;
    final lineY = _lineY(width);
    if (!_hasBranch) return lineY + 14;
    _branchLabel!.layout(maxWidth: _branchSpan + _pad);
    return lineY + _branchDrop + 12 + _branchLabel.height + 4;
  }

  @override
  void paint(Canvas canvas, Size size) {
    final xs = _xs(size.width);
    final y = _lineY(size.width);
    final last = saga.stations.length - 1;
    final scale = compact ? 0.62 : 1.0;
    final done = progress.clamp(-1.0, last.toDouble());

    double xAt(double p) {
      if (p <= 0) return xs.first;
      final i = p.floor().clamp(0, last);
      final j = p.ceil().clamp(0, last);
      return ui.lerpDouble(xs[i], xs[j], p - i)!;
    }

    // The track ahead, then the part already travelled.
    canvas.drawLine(
      Offset(xs.first, y),
      Offset(xs.last, y),
      Paint()
        ..color = Color.lerp(_ink, TransitColors.page, 0.66)!
        ..strokeWidth = compact ? 2 : 3
        ..strokeCap = StrokeCap.round,
    );
    if (done > 0) {
      canvas.drawLine(
        Offset(xs.first, y),
        Offset(xAt(done), y),
        Paint()
          ..color = _ink
          ..strokeWidth = compact ? 3 : 5
          ..strokeCap = StrokeCap.round,
      );
    }

    // The compensation branch: dashed scarlet, 45 degrees down, then on to the Released station.
    final arrivedAtEnd = !travelling && saga.current == last;
    if (_hasBranch && arrivedAtEnd) {
      final start = Offset(xs.last, y);
      final knee = Offset(xs.last + _branchDrop, y + _branchDrop);
      final end = Offset(size.width - _pad, y + _branchDrop);
      final dash = Paint()
        ..color = TransitColors.scarlet
        ..strokeWidth = compact ? 2 : 3
        ..strokeCap = StrokeCap.butt;
      _dashed(canvas, start, knee, dash, compact ? 3 : 6, compact ? 2 : 4);
      _dashed(canvas, knee, end, dash, compact ? 3 : 6, compact ? 2 : 4);
      _ring(canvas, end, 6 * scale, TransitColors.scarlet, stroke: 2 * scale);
      if (_branchLabel case final label?) {
        label.layout(maxWidth: _branchSpan + _pad);
        label.paint(canvas, Offset(size.width - label.width, end.dy + 10));
      }
    }

    // Stations.
    for (var i = 0; i <= last; i++) {
      final c = Offset(xs[i], y);
      final reached = i <= done && !(travelling && i == saga.current);
      final isTerminus = i == last;
      if (isTerminus && saga.isFinal && reached) {
        if (_suspended) {
          _ring(canvas, c, 9 * scale, TransitColors.scarlet, stroke: 3 * scale, core: TransitColors.scarlet);
        } else {
          _ring(canvas, c, 9 * scale, TransitColors.porcelain, stroke: 3 * scale, core: _ink);
        }
      } else if (i == saga.current && reached && !saga.isFinal) {
        if (pulse < 1) {
          final t = Curves.easeOut.transform(pulse);
          canvas.drawCircle(
            c,
            ui.lerpDouble(8, 17, t)! * scale,
            Paint()
              ..style = PaintingStyle.stroke
              ..strokeWidth = 1.5
              ..color = TransitColors.porcelain.withValues(alpha: 0.55 * (1 - t)),
          );
        }
        _ring(canvas, c, 7.5 * scale, TransitColors.porcelain, stroke: 2.5 * scale, core: _coreFor(_ink));
      } else if (reached) {
        canvas
          ..drawCircle(c, 6.5 * scale, Paint()..color = TransitColors.page)
          ..drawCircle(c, 4.5 * scale, Paint()..color = TransitColors.porcelain);
      } else {
        _ring(canvas, c, 4.5 * scale, TransitColors.faint, stroke: 1.5);
      }
    }

    // The train, while it travels.
    if (travelling) {
      final c = Offset(xAt(done), y);
      canvas
        ..drawCircle(c, 7 * scale, Paint()..color = TransitColors.page)
        ..drawCircle(c, 5 * scale, Paint()..color = TransitColors.porcelain);
    }

    // Labels above their stations: the first left-aligned, the last right-aligned, the others centred.
    if (!compact) {
      _layoutLabels(size.width);
      for (var i = 0; i <= last; i++) {
        final label = _labels[i];
        label.paint(canvas, Offset(_lefts[i], y - 14 - label.height));
      }
    }
  }

  /// The core of a ring on a porcelain line stays visible: midnight instead of porcelain.
  static Color _coreFor(Color ink) => ink == TransitColors.porcelain ? TransitColors.page : ink;

  static void _ring(Canvas canvas, Offset c, double r, Color color, {required double stroke, Color? core}) {
    canvas
      ..drawCircle(c, r, Paint()..color = TransitColors.page)
      ..drawCircle(
        c,
        r,
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = stroke
          ..color = color,
      );
    if (core != null) canvas.drawCircle(c, r * 0.42, Paint()..color = core);
  }

  static void _dashed(Canvas canvas, Offset a, Offset b, Paint paint, double dash, double gap) {
    final length = (b - a).distance;
    if (length == 0) return;
    final dir = (b - a) / length;
    for (var d = 0.0; d < length; d += dash + gap) {
      canvas.drawLine(a + dir * d, a + dir * math.min(d + dash, length), paint);
    }
  }

  @override
  bool shouldRepaint(_SagaPainter old) =>
      old.saga != saga ||
      old.progress != progress ||
      old.travelling != travelling ||
      old.pulse != pulse ||
      old.compact != compact ||
      old.textScaler != textScaler;
}

/// A short line-ink chip with the line's name, as on a departures board.
class LineChip extends StatelessWidget {
  const LineChip({super.key, required this.line, this.label, this.showLabel = true});

  final TransitLine line;

  /// Defaults to the line's name.
  final String? label;

  /// `false` draws the ink bar alone where the screen already names the line; screen readers still hear it.
  final bool showLabel;

  @override
  Widget build(BuildContext context) {
    final text = label ?? line.label;
    return Semantics(
      label: '$text line',
      child: ExcludeSemantics(
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            Container(
              width: 18,
              height: 5,
              decoration: BoxDecoration(color: TransitColors.ink(line), borderRadius: BorderRadius.circular(3)),
            ),
            if (showLabel) ...[const SizedBox(width: 8), Text(stationCase(text), style: TransitText.station)],
          ],
        ),
      ),
    );
  }
}
