import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/saga/saga.dart';
import 'package:wallet_mobile/core/ui/theme.dart';

double _luminance(Color c) {
  double channel(double v) => v <= 0.04045 ? v / 12.92 : math.pow((v + 0.055) / 1.055, 2.4).toDouble();
  return 0.2126 * channel(c.r) + 0.7152 * channel(c.g) + 0.0722 * channel(c.b);
}

double contrast(Color a, Color b) {
  final (x, y) = (_luminance(a), _luminance(b));
  return (math.max(x, y) + 0.05) / (math.min(x, y) + 0.05);
}

void main() {
  for (final (name, c) in [('light', WalletColors.light), ('dark', WalletColors.dark)]) {
    group('$name theme meets WCAG AA', () {
      void text(String what, Color fg, Color bg) =>
          test('text: $what', () => expect(contrast(fg, bg), greaterThanOrEqualTo(4.5)));
      void graphic(String what, Color fg, Color bg) =>
          test('control: $what', () => expect(contrast(fg, bg), greaterThanOrEqualTo(3)));

      for (final (surface, bg) in [('page', c.page), ('card', c.card), ('field', c.field)]) {
        text('fg on $surface', c.fg, bg);
        text('secondary on $surface', c.fgSecondary, bg);
        text('muted on $surface', c.muted, bg);
        text('alert text on $surface', c.alertText, bg);
        graphic('control edge on $surface', c.control, bg);
      }
      text('header text', c.onHeader, c.headerEnd);
      text('header muted text', c.onHeaderMuted, c.headerEnd);
      text('action', c.onAction, c.action);
      text('selected', c.onSelected, c.selected);
      text('bar pill', c.onBarSelected, c.barSelected);
      text('rail pill', c.onRailSelected, c.railSelected);
      text('muted on bar', c.muted, c.bar);
      for (final stop in (c.balance as LinearGradient).colors) {
        text('balance on $stop', c.onBalance, stop);
      }
      text('done pill', c.onDone, c.done);
      text('waiting pill', c.onWaiting, c.waiting);
      text('alert on its ground', c.alertText, c.alertGround);
      for (final line in TransitLine.values) {
        final tile = c.tile(line);
        text('${line.label} tile', tile.ink, tile.fill);
        graphic('${line.label} chip icon', tile.onChip, tile.chip);
        text('${line.label} money text on the card', c.text(line), c.card);
        graphic('${line.label} line on the card', c.line(line), c.card);
        graphic('check on the ${line.label} line', c.onLine, c.line(line));
      }
    });
  }

  group('one soft shadow, tabular money', () {
    for (final (name, theme) in [('light', lightTheme), ('dark', darkTheme)]) {
      test('$name: cards have no rim, only the shadow', () {
        final shape = theme.cardTheme.shape! as RoundedRectangleBorder;
        expect(shape.side, BorderSide.none);
        expect(shape.borderRadius, WalletRadii.cardBorder);
      });
      test('$name: display and headline sizes use tabular figures', () {
        final t = theme.textTheme;
        for (final style in [
          t.displayLarge,
          t.displayMedium,
          t.displaySmall,
          t.headlineLarge,
          t.headlineMedium,
          t.headlineSmall,
        ]) {
          expect(style!.fontFeatures, contains(const FontFeature.tabularFigures()));
        }
      });
    }
    test('amounts in lists use tabular figures', () {
      expect(WalletText.money.fontFeatures, contains(const FontFeature.tabularFigures()));
    });
    test('Move money tiles have a 16dp radius', () => expect(WalletRadii.tile, 16));
  });
}
