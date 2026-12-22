import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

import '../saga/saga.dart';
import 'theme.dart';

/// The signature: an operation drawn as a line of steps, in its money's colour.
///
/// Done steps are filled with a check; the current one is a ring with a gentle pulse (a few beats after each change,
/// then still). When the state moves on, a dot travels to the next step (220 ms, exponential ease-out) and the step
/// fills. A failure ends in the alert colour with a cross and, when the saga gives a hold back, a dashed line goes on
/// to `Released`. With animations off (`MediaQuery.disableAnimations`) nothing travels or pulses.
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
    final colors = context.colors;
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
                colors: colors,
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
    required this.colors,
    required this.progress,
    required this.travelling,
    required this.pulse,
    required this.compact,
    required this.textScaler,
  });

  final SagaState saga;
  final WalletColors colors;
  final double progress;
  final bool travelling;
  final double pulse;
  final bool compact;
  final TextScaler textScaler;

  Color get _ink => colors.line(saga.line);
  bool get _suspended => saga.outcome == SagaOutcome.suspended;

  int get _last => saga.stations.length - 1;

  /// The steps drawn: the stations, then `Released` when a failure gives the hold back.
  late final List<String> _names = [...saga.stations, if (_suspended && saga.branch != null) saga.branch!];

  double get _radius => compact ? 5 : 10;
  double get _lineY => compact ? 7 : 16;
  static const _labelTop = 34.0;
  static const _labelSize = 13.0;

  /// Names longer than their column step down to this size at most, then wrap between words.
  static const _smallestLabel = 9.5;

  /// Every step sits in the middle of an equal column, so names never meet their neighbours; a compact line runs from
  /// edge to edge.
  List<double> _xs(double width) {
    final n = _names.length;
    if (compact) {
      final span = width - 2 * _radius;
      return [for (var i = 0; i < n; i++) n == 1 ? _radius : _radius + span * i / (n - 1)];
    }
    return [for (var i = 0; i < n; i++) width * (i + 0.5) / n];
  }

  double _laidOutFor = -1;
  List<TextPainter> _labels = const [];

  void _layoutLabels(double width) {
    if (_laidOutFor == width) return;
    _laidOutFor = width;
    final column = math.max(1.0, width / _names.length - 4);
    final scale = textScaler.clamp(maxScaleFactor: 1.3).scale(_labelSize) / _labelSize;
    var size = _labelSize * scale;
    List<TextPainter> at(double size) => [
      for (var i = 0; i < _names.length; i++)
        TextPainter(
          text: TextSpan(
            text: _names[i],
            style: WalletText.label.copyWith(
              color: _labelColor(i),
              fontSize: size,
              fontWeight: i == saga.current ? FontWeight.w700 : FontWeight.w600,
            ),
          ),
          textDirection: TextDirection.ltr,
          textAlign: TextAlign.center,
          maxLines: 2,
        ),
    ];
    _labels = at(size);
    double longestWord() => _labels.fold(0, (w, label) {
      label.layout();
      return math.max(w, label.minIntrinsicWidth);
    });
    while (size > _smallestLabel && longestWord() > column) {
      size = math.max(_smallestLabel, size - 0.5);
      _labels = at(size);
    }
    for (final label in _labels) {
      // The last step down may not have been measured yet (the loop stops on the size before measuring).
      label.layout();
      label.layout(minWidth: column, maxWidth: math.max(column, label.minIntrinsicWidth.ceilToDouble()));
    }
  }

  Color _labelColor(int i) {
    if (_suspended && i >= _last) return colors.alertText;
    return i <= saga.current ? colors.fg : colors.muted;
  }

  double heightFor(double width) {
    if (compact) return 14;
    _layoutLabels(width);
    return _labelTop + _labels.fold(0.0, (h, label) => math.max(h, label.height));
  }

  @override
  void paint(Canvas canvas, Size size) {
    final xs = _xs(size.width);
    final y = _lineY;
    final last = _last;
    final done = progress.clamp(-1.0, last.toDouble());
    final stroke = compact ? 2.5 : 4.0;

    double xAt(double p) {
      if (p <= 0) return xs.first;
      final i = p.floor().clamp(0, last);
      final j = p.ceil().clamp(0, last);
      return ui.lerpDouble(xs[i], xs[j], p - i)!;
    }

    Paint pen(Color color, [double? width]) => Paint()
      ..color = color
      ..strokeWidth = width ?? stroke
      ..strokeCap = StrokeCap.round;

    // The way ahead, then the part already done.
    canvas.drawLine(Offset(xs.first, y), Offset(xs[last], y), pen(colors.track));
    if (done > 0) canvas.drawLine(Offset(xs.first, y), Offset(xAt(done), y), pen(_ink));

    // The hold given back: a dashed line on to Released.
    final ended = !travelling && saga.current == last;
    if (_names.length > saga.stations.length && ended) {
      _dashed(canvas, Offset(xs[last], y), Offset(xs.last, y), pen(colors.alert)..strokeCap = StrokeCap.butt);
      _step(canvas, Offset(xs.last, y), colors.card, edge: colors.alert, mark: colors.alert);
    }

    for (var i = 0; i <= last; i++) {
      final c = Offset(xs[i], y);
      final reached = i <= done && !(travelling && i == saga.current);
      if (!reached) {
        canvas
          ..drawCircle(c, _radius * 0.8, Paint()..color = colors.card)
          ..drawCircle(c, _radius * 0.8, _ring(colors.control, compact ? 1.5 : 2));
      } else if (i == last && saga.isFinal && _suspended) {
        _step(canvas, c, colors.alert, mark: colors.card, cross: true);
      } else if (i == saga.current && !saga.isFinal) {
        if (pulse < 1) {
          final t = Curves.easeOut.transform(pulse);
          canvas.drawCircle(c, ui.lerpDouble(_radius, 16, t)!, _ring(_ink.withValues(alpha: 0.6 * (1 - t)), 2));
        }
        canvas
          ..drawCircle(c, _radius, Paint()..color = colors.card)
          ..drawCircle(c, _radius - (compact ? 0.5 : 1), _ring(_ink, compact ? 3 : 6));
      } else {
        _step(canvas, c, _ink, mark: colors.onLine);
      }
    }

    // The dot, while it travels.
    if (travelling) canvas.drawCircle(Offset(xAt(done), y), _radius * 0.8, Paint()..color = _ink);

    if (!compact) {
      _layoutLabels(size.width);
      for (var i = 0; i < _labels.length; i++) {
        _labels[i].paint(canvas, Offset(xs[i] - _labels[i].width / 2, _labelTop));
      }
    }
  }

  static Paint _ring(Color color, double width) => Paint()
    ..style = PaintingStyle.stroke
    ..strokeWidth = width
    ..color = color;

  /// A filled step with a check (or a cross); the small form has no room for the mark.
  void _step(Canvas canvas, Offset c, Color fill, {required Color mark, Color? edge, bool cross = false}) {
    canvas.drawCircle(c, _radius, Paint()..color = fill);
    if (edge != null) canvas.drawCircle(c, _radius - 1, _ring(edge, compact ? 1.5 : 2));
    if (compact) return;
    final pen = _ring(mark, 2.2)
      ..strokeCap = StrokeCap.round
      ..strokeJoin = StrokeJoin.round;
    if (cross) {
      canvas
        ..drawLine(c + const Offset(-3.2, -3.2), c + const Offset(3.2, 3.2), pen)
        ..drawLine(c + const Offset(3.2, -3.2), c + const Offset(-3.2, 3.2), pen);
    } else {
      canvas.drawPath(
        Path()
          ..moveTo(c.dx - 4.2, c.dy + 0.3)
          ..lineTo(c.dx - 1.2, c.dy + 3.2)
          ..lineTo(c.dx + 4.4, c.dy - 3),
        pen,
      );
    }
  }

  void _dashed(Canvas canvas, Offset a, Offset b, Paint paint) {
    final (dash, gap) = compact ? (3.0, 2.0) : (6.0, 4.0);
    for (var x = a.dx; x < b.dx; x += dash + gap) {
      canvas.drawLine(Offset(x, a.dy), Offset(math.min(x + dash, b.dx), a.dy), paint);
    }
  }

  @override
  bool shouldRepaint(_SagaPainter old) =>
      old.saga != saga ||
      old.colors != colors ||
      old.progress != progress ||
      old.travelling != travelling ||
      old.pulse != pulse ||
      old.compact != compact ||
      old.textScaler != textScaler;
}

/// A money's name (or [label]) after a dot in its colour (a legend, a tag).
class LineChip extends StatelessWidget {
  const LineChip({super.key, required this.line, this.label});

  final TransitLine line;

  /// What to call it, e.g. the operation; defaults to the line's name.
  final String? label;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    final text = label ?? line.label;
    return Semantics(
      label: label ?? '${line.label} line',
      child: ExcludeSemantics(
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            Container(
              width: 10,
              height: 10,
              decoration: BoxDecoration(color: colors.line(line), shape: BoxShape.circle),
            ),
            const SizedBox(width: 7),
            Flexible(
              child: Text(text, style: WalletText.label.copyWith(color: colors.text(line))),
            ),
          ],
        ),
      ),
    );
  }
}
