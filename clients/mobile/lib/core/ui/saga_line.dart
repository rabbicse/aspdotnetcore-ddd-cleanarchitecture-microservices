import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

import '../saga/saga.dart';
import 'theme.dart';

/// The signature: an operation drawn as a line of steps, in its money's colour.
///
/// The full form matches web's (`components/saga-line.tsx`): stations spaced evenly with 7% kept free at each end and
/// their names above the line. Done stations are filled with a tick (18dp); the current one is a 24dp ring with a
/// gentle pulse (a few beats after each change, then still); the terminus reached is 24dp, filled. When the state moves
/// on, a dot travels to the next station (220 ms, exponential ease-out) and the station fills. A failure leaves the
/// line at 45 degrees in the alert colour, down to a second row and along to its terminus (a cross) and, when the saga
/// gives a hold back, on in dashes to `Released`; the main stations it never reached stay drawn ahead. With animations
/// off (`MediaQuery.disableAnimations`) nothing travels or pulses.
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
              if (widget.compact) {
                return CustomPaint(
                  size: Size(width, _CompactPainter.height),
                  painter: _CompactPainter(saga: saga, colors: colors),
                );
              }
              final painter = _FullPainter(
                saga: saga,
                colors: colors,
                progress: _progress,
                travelling: _travel.value < 1,
                pulse: _shouldPulse ? _pulse.value : 1,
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

/// How a station of the full form is drawn (web's `StationState`).
enum _Station { passed, current, upcoming, end, failed, released }

class _FullPainter extends CustomPainter {
  _FullPainter({
    required this.saga,
    required this.colors,
    required this.progress,
    required this.travelling,
    required this.pulse,
    required this.textScaler,
  });

  final SagaState saga;
  final WalletColors colors;
  final double progress;
  final bool travelling;
  final double pulse;
  final TextScaler textScaler;

  /// Kept free at each end, as a share of the width, so the first and last names fit.
  static const _pad = 0.07;

  /// The 45 degree leg of a failure: as wide as it is deep.
  static const _branch = 46.0;

  /// From the line up to the bottom of a name, and from the second row down to the top of one.
  static const _labelAbove = 19.0;
  static const _labelBelow = 20.0;

  static const _small = 9.0;
  static const _big = 12.0;
  static const _rim = 3.0;

  /// Names step down to this size at most (large text on a narrow line), then wrap between words.
  static const _smallestLabel = 9.5;

  Color get _ink => colors.line(saga.line);
  bool get _failed => saga.outcome == SagaOutcome.suspended;
  int get _last => saga.stations.length - 1;

  /// The main row: the stations, or on a failure those before it and then the terminus it never reached.
  late final List<String> _main = _failed ? [...saga.stations.take(_last), ?saga.terminus] : saga.stations;

  /// The station the failure leaves the line at: the one before the failure terminus.
  int get _stoppedAt => _last - 1;

  /// On a failure, the second row: the failure terminus under the main terminus, then `Released`.
  late final List<String> _second = _failed ? [saga.stations.last, ?saga.branch] : const [];
  int get _failColumn => _last;

  int get _columns => _failed ? _last + 1 + (saga.branch != null ? 1 : 0) : _main.length;

  double _x(double width, int column) {
    final pad = width * _pad;
    return pad + column * (width - 2 * pad) / math.max(1, _columns - 1);
  }

  _Station _mainState(int i) {
    if (_failed) return i <= _stoppedAt && (!travelling || i <= progress) ? _Station.passed : _Station.upcoming;
    if (saga.outcome == SagaOutcome.arrived) return i == _main.length - 1 ? _Station.end : _Station.passed;
    // While the dot travels, the station it heads for is not reached yet.
    if (i < saga.current && !(travelling && i >= progress)) return _Station.passed;
    if (i == saga.current && !travelling) return _Station.current;
    return _Station.upcoming;
  }

  Color _labelColor(_Station state) => switch (state) {
    _Station.current || _Station.end => colors.fg,
    _Station.failed || _Station.released => colors.alertText,
    _Station.passed => colors.fgSecondary,
    _Station.upcoming => colors.muted,
  };

  double _laidOutFor = -1;
  List<TextPainter> _mainLabels = const [];
  List<TextPainter> _secondLabels = const [];
  List<double> _mainLefts = const [];
  List<double> _secondLefts = const [];

  /// Web's sizes: 14 on a wide line, 12 on a narrow one (under 416dp), with the text scale (at most 1.3). Names that
  /// would meet a neighbour or the edge step down, first on one line, then wrapping.
  void _layoutLabels(double width) {
    if (_laidOutFor == width) return;
    _laidOutFor = width;
    final base = textScaler.clamp(maxScaleFactor: 1.3).scale(width < 416 ? 12 : 14);
    final step = _columns > 1 ? _x(width, 1) - _x(width, 0) : width;
    final column = math.max(1.0, step - 4);
    final mainStates = [for (var i = 0; i < _main.length; i++) _mainState(i)];
    final secondStates = [_Station.failed, if (saga.branch != null) _Station.released];

    List<TextPainter> build(List<String> names, List<_Station> states, double size, bool wrap) => [
      for (var i = 0; i < names.length; i++)
        TextPainter(
          text: TextSpan(
            text: names[i],
            style: WalletText.label.copyWith(color: _labelColor(states[i]), fontSize: size, height: 1.15),
          ),
          textDirection: TextDirection.ltr,
          textAlign: TextAlign.center,
          maxLines: wrap ? 2 : 1,
        )..layout(maxWidth: wrap ? column : double.infinity),
    ];

    // Centred on their station, then held inside the line.
    List<double> place(List<TextPainter> labels, int firstColumn) => [
      for (var i = 0; i < labels.length; i++)
        (_x(width, firstColumn + i) - labels[i].width / 2).clamp(0.0, math.max(0.0, width - labels[i].width)),
    ];
    bool fits(List<TextPainter> labels, List<double> lefts) {
      for (var i = 0; i < labels.length; i++) {
        if (labels[i].width > width) return false;
        if (i > 0 && lefts[i - 1] + labels[i - 1].width + 4 > lefts[i]) return false;
      }
      return true;
    }

    for (final wrap in [false, true]) {
      for (var size = base; ; size = math.max(_smallestLabel, size - 0.5)) {
        _mainLabels = build(_main, mainStates, size, wrap);
        _secondLabels = build(_second, secondStates, size, wrap);
        _mainLefts = place(_mainLabels, 0);
        _secondLefts = place(_secondLabels, _failColumn);
        final words = wrap && [..._mainLabels, ..._secondLabels].any((l) => l.minIntrinsicWidth > column);
        if (!words && fits(_mainLabels, _mainLefts) && fits(_secondLabels, _secondLefts)) return;
        if (size <= _smallestLabel) break;
      }
    }
  }

  double _labelBlock() => _mainLabels.fold(0.0, (h, label) => math.max(h, label.height));
  double _lineY() => _labelBlock() + _labelAbove;

  /// The depth of the failure's second row: the 45 degree leg, shorter only when the stations are closer than it.
  double _drop(double width) => math.min(_branch, _x(width, _failColumn) - _x(width, _stoppedAt));

  double heightFor(double width) {
    _layoutLabels(width);
    final y = _lineY();
    if (!_failed) return y + _big + 4;
    final second = _secondLabels.fold(0.0, (h, label) => math.max(h, label.height));
    return y + _drop(width) + _labelBelow + second + 2;
  }

  @override
  void paint(Canvas canvas, Size size) {
    final width = size.width;
    _layoutLabels(width);
    final y = _lineY();
    double x(int column) => _x(width, column);
    final mainLast = _main.length - 1;

    double xAt(double p) {
      if (p <= 0) return x(0);
      final i = p.floor().clamp(0, mainLast);
      final j = p.ceil().clamp(0, mainLast);
      return ui.lerpDouble(x(i), x(j), p - i)!;
    }

    Paint pen(Color color, double width) => Paint()
      ..color = color
      ..strokeWidth = width
      ..strokeCap = StrokeCap.round;

    // The way ahead, then the part already done.
    if (mainLast > 0) canvas.drawLine(Offset(x(0), y), Offset(x(mainLast), y), pen(colors.track, 4));
    final done = _failed
        ? (travelling ? math.min(progress, _stoppedAt.toDouble()) : _stoppedAt.toDouble())
        : saga.outcome == SagaOutcome.arrived
        ? mainLast.toDouble()
        : progress.clamp(-1.0, mainLast.toDouble());
    if (done > 0) canvas.drawLine(Offset(x(0), y), Offset(xAt(done), y), pen(_ink, 4));

    // A failure: 45 degrees down from where it stopped, along to its terminus, then dashes on to Released.
    final drop = _failed ? _drop(width) : 0.0;
    final y2 = y + drop;
    if (_failed) {
      final from = Offset(x(_stoppedAt), y);
      final alert = pen(colors.alert, 3)..strokeCap = StrokeCap.butt;
      canvas
        ..drawLine(from, from + Offset(drop, drop), alert)
        ..drawLine(from + Offset(drop, drop), Offset(x(_failColumn), y2), alert);
      if (saga.branch != null) _dashed(canvas, Offset(x(_failColumn), y2), Offset(x(_failColumn + 1), y2), alert);
    }

    for (var i = 0; i <= mainLast; i++) {
      _station(canvas, Offset(x(i), y), _mainState(i));
    }
    if (_failed) {
      // Reached once the dot gets there.
      _station(canvas, Offset(x(_failColumn), y2), travelling ? _Station.upcoming : _Station.failed);
      if (saga.branch != null) {
        _station(canvas, Offset(x(_failColumn + 1), y2), travelling ? _Station.upcoming : _Station.released);
      }
    }

    // The dot, while it travels: along the line, and on a failure down the branch to its terminus.
    if (travelling) {
      var at = Offset(xAt(done), y);
      var color = _ink;
      if (_failed && progress > _stoppedAt) {
        final t = (progress - _stoppedAt).clamp(0.0, 1.0);
        final from = Offset(x(_stoppedAt), y);
        final corner = from + Offset(drop, drop);
        final end = Offset(x(_failColumn), y2);
        final leg = drop * math.sqrt2;
        final run = end.dx - corner.dx;
        final along = t * (leg + run);
        at = along <= leg ? Offset.lerp(from, corner, leg == 0 ? 1 : along / leg)! : corner + Offset(along - leg, 0);
        color = colors.alert;
      }
      canvas.drawCircle(at, 4, Paint()..color = color);
    }

    for (var i = 0; i < _mainLabels.length; i++) {
      _mainLabels[i].paint(canvas, Offset(_mainLefts[i], y - _labelAbove - _mainLabels[i].height));
    }
    for (var i = 0; i < _secondLabels.length; i++) {
      _secondLabels[i].paint(canvas, Offset(_secondLefts[i], y2 + _labelBelow));
    }
  }

  void _station(Canvas canvas, Offset c, _Station state) {
    final big = state == _Station.current || state == _Station.end || state == _Station.failed;
    final r = big ? _big : _small;
    switch (state) {
      case _Station.passed || _Station.end:
        canvas.drawCircle(c, r, Paint()..color = _ink);
        _mark(canvas, c, big ? 12 : 10, cross: false);
      case _Station.failed:
        canvas.drawCircle(c, r, Paint()..color = colors.alert);
        _mark(canvas, c, 12, cross: true);
      case _Station.current:
        if (pulse < 1) {
          final t = Curves.easeOut.transform(pulse);
          canvas.drawCircle(c, ui.lerpDouble(r, r * 2.1, t)!, _ring(_ink.withValues(alpha: 0.6 * (1 - t)), 2));
        }
        canvas
          ..drawCircle(c, r, Paint()..color = colors.card)
          ..drawCircle(c, r - _rim / 2, _ring(_ink, _rim));
      case _Station.upcoming:
        canvas
          ..drawCircle(c, r, Paint()..color = colors.card)
          ..drawCircle(c, r - _rim / 2, _ring(colors.track, _rim));
      case _Station.released:
        canvas.drawCircle(c, r, Paint()..color = colors.card);
        // A dashed rim: eight dashes round the ring.
        final rim = _ring(colors.alert, _rim);
        final rect = Rect.fromCircle(center: c, radius: r - _rim / 2);
        for (var k = 0; k < 8; k++) {
          canvas.drawArc(rect, k * math.pi / 4, math.pi / 7, false, rim);
        }
    }
  }

  /// A tick (or a cross) in the card colour, on web's 8-unit grid drawn [size] wide.
  void _mark(Canvas canvas, Offset c, double size, {required bool cross}) {
    final u = size / 8;
    final o = c - Offset(size / 2, size / 2);
    final pen = _ring(colors.card, 1.6 * u)
      ..strokeCap = StrokeCap.round
      ..strokeJoin = StrokeJoin.round;
    if (cross) {
      canvas
        ..drawLine(o + Offset(1.5 * u, 1.5 * u), o + Offset(6.5 * u, 6.5 * u), pen)
        ..drawLine(o + Offset(6.5 * u, 1.5 * u), o + Offset(1.5 * u, 6.5 * u), pen);
    } else {
      canvas.drawPath(
        Path()
          ..moveTo(o.dx + 1 * u, o.dy + 4.5 * u)
          ..lineTo(o.dx + 3 * u, o.dy + 6.5 * u)
          ..lineTo(o.dx + 7 * u, o.dy + 2 * u),
        pen,
      );
    }
  }

  /// Dashes of 6 with gaps of 4, along a row.
  void _dashed(Canvas canvas, Offset a, Offset b, Paint paint) {
    for (var x = a.dx; x < b.dx; x += 10) {
      canvas.drawLine(Offset(x, a.dy), Offset(math.min(x + 6, b.dx), a.dy), paint);
    }
  }

  @override
  bool shouldRepaint(_FullPainter old) =>
      old.saga != saga ||
      old.colors != colors ||
      old.progress != progress ||
      old.travelling != travelling ||
      old.pulse != pulse ||
      old.textScaler != textScaler;
}

/// The small form for history rows: the same line in miniature, edge to edge, no names, no marks, no motion.
class _CompactPainter extends CustomPainter {
  _CompactPainter({required this.saga, required this.colors});

  final SagaState saga;
  final WalletColors colors;

  static const height = 14.0;
  static const _radius = 5.0;
  static const _y = 7.0;

  Color get _ink => colors.line(saga.line);
  bool get _suspended => saga.outcome == SagaOutcome.suspended;
  int get _last => saga.stations.length - 1;

  /// The steps drawn: the stations, then `Released` when a failure gives the hold back.
  late final List<String> _names = [...saga.stations, if (_suspended && saga.branch != null) saga.branch!];

  @override
  void paint(Canvas canvas, Size size) {
    final n = _names.length;
    final span = size.width - 2 * _radius;
    final xs = [for (var i = 0; i < n; i++) n == 1 ? _radius : _radius + span * i / (n - 1)];
    final last = _last;
    final done = saga.current.clamp(-1, last).toDouble();
    Paint pen(Color color) => Paint()
      ..color = color
      ..strokeWidth = 2.5
      ..strokeCap = StrokeCap.round;

    canvas.drawLine(Offset(xs.first, _y), Offset(xs[last], _y), pen(colors.track));
    if (done > 0) canvas.drawLine(Offset(xs.first, _y), Offset(xs[done.toInt()], _y), pen(_ink));

    if (n > saga.stations.length && saga.current == last) {
      final dash = pen(colors.alert)..strokeCap = StrokeCap.butt;
      for (var x = xs[last]; x < xs.last; x += 5) {
        canvas.drawLine(Offset(x, _y), Offset(math.min(x + 3, xs.last), _y), dash);
      }
      canvas
        ..drawCircle(Offset(xs.last, _y), _radius, Paint()..color = colors.card)
        ..drawCircle(Offset(xs.last, _y), _radius - 1, _ring(colors.alert, 1.5));
    }

    for (var i = 0; i <= last; i++) {
      final c = Offset(xs[i], _y);
      if (i > done) {
        canvas
          ..drawCircle(c, _radius * 0.8, Paint()..color = colors.card)
          ..drawCircle(c, _radius * 0.8, _ring(colors.control, 1.5));
      } else if (i == last && _suspended) {
        canvas.drawCircle(c, _radius, Paint()..color = colors.alert);
      } else if (i == saga.current && !saga.isFinal) {
        canvas
          ..drawCircle(c, _radius, Paint()..color = colors.card)
          ..drawCircle(c, _radius - 0.5, _ring(_ink, 3));
      } else {
        canvas.drawCircle(c, _radius, Paint()..color = _ink);
      }
    }
  }

  @override
  bool shouldRepaint(_CompactPainter old) => old.saga != saga || old.colors != colors;
}

Paint _ring(Color color, double width) => Paint()
  ..style = PaintingStyle.stroke
  ..strokeWidth = width
  ..color = color;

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
