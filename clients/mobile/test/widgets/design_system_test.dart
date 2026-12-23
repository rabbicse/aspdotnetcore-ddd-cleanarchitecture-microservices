import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/saga/saga.dart';
import 'package:wallet_mobile/core/ui/brand.dart';
import 'package:wallet_mobile/core/ui/common_widgets.dart';
import 'package:wallet_mobile/core/ui/money_widgets.dart';
import 'package:wallet_mobile/core/ui/saga_line.dart';
import 'package:wallet_mobile/core/ui/theme.dart';
import 'package:wallet_mobile/features/wallet/domain/wallet_models.dart';
import 'package:wallet_mobile/features/wallet/domain/wallet_sagas.dart';
import 'package:wallet_mobile/features/wallet/presentation/confirm_dialog.dart';

Widget _host(Widget child, {ThemeData? theme, double width = 360}) => MaterialApp(
  theme: theme ?? lightTheme,
  home: MediaQuery(
    data: const MediaQueryData(disableAnimations: true, size: Size(360, 800)),
    child: Scaffold(
      body: Align(
        alignment: Alignment.topLeft,
        child: SizedBox(width: width, child: child),
      ),
    ),
  ),
);

Withdrawal _withdrawal(String status) => Withdrawal.fromJson({
  'withdrawalId': 'wd1',
  'walletId': 'w1',
  'amount': 25000,
  'currency': 'BDT',
  'status': status,
  'failureReason': status == 'Failed' ? 'bank-declined' : null,
});

void main() {
  group('StatusPill', () {
    testWidgets('a glyph before the word for each tone; the word is what is read', (tester) async {
      final handle = tester.ensureSemantics();
      await tester.pumpWidget(
        _host(
          const Wrap(
            children: [
              StatusPill('Done', tone: PillTone.done),
              StatusPill('In progress', tone: PillTone.waiting),
              StatusPill('Stopped', tone: PillTone.alert),
            ],
          ),
        ),
      );
      for (final tone in PillTone.values) {
        expect(find.byKey(ValueKey('pillGlyph-${tone.name}')), findsOneWidget);
      }
      expect(find.bySemanticsLabel('Done'), findsOneWidget);
      expect(find.bySemanticsLabel('In progress'), findsOneWidget);
      expect(find.bySemanticsLabel('Stopped'), findsOneWidget);
      // The glyph comes first.
      expect(
        tester.getTopLeft(find.byKey(const ValueKey('pillGlyph-done'))).dx,
        lessThan(tester.getTopLeft(find.text('Done')).dx),
      );
      handle.dispose();
    });

    testWidgets('keeps its own ground, and on a tile a card rim sets it apart', (tester) async {
      await tester.pumpWidget(_host(const StatusPill('In progress', tone: PillTone.waiting, onTile: true)));
      final box = tester.widget<DecoratedBox>(
        find.ancestor(of: find.text('In progress'), matching: find.byType(DecoratedBox)).first,
      );
      final decoration = box.decoration as BoxDecoration;
      expect(decoration.color, WalletColors.light.waiting);
      expect((decoration.border! as Border).top.color, WalletColors.light.card);
    });
  });

  test('WalletMark: four strokes, one per money, the identity one included', () {
    expect(MarkPainter.strokes.map((s) => s.$1), unorderedEquals(TransitLine.values));
  });

  testWidgets('Panel: no rim, only the shadow; a stop still takes the alert rim', (tester) async {
    await tester.pumpWidget(_host(const Panel(child: Text('plain'))));
    final plain = tester.widget<Material>(find.ancestor(of: find.text('plain'), matching: find.byType(Material)).first);
    expect((plain.shape! as RoundedRectangleBorder).side, BorderSide.none);

    await tester.pumpWidget(_host(Panel(outline: WalletColors.light.alert, child: const Text('stopped'))));
    final stopped = tester.widget<Material>(
      find.ancestor(of: find.text('stopped'), matching: find.byType(Material)).first,
    );
    expect((stopped.shape! as RoundedRectangleBorder).side.color, WalletColors.light.alert);
  });

  testWidgets('Move money tiles: 16dp radius', (tester) async {
    await tester.pumpWidget(_host(MoneyTileButton(line: TransitLine.moneyIn, label: 'Top up', onPressed: () {})));
    final tile = tester.widget<Material>(
      find.descendant(of: find.byType(MoneyTileButton), matching: find.byType(Material)).first,
    );
    expect((tile.shape! as RoundedRectangleBorder).borderRadius, WalletRadii.tileBorder);
  });

  group('SagaLine', () {
    for (final width in [292.0, 328.0, 600.0]) {
      testWidgets('a stopped withdrawal drops to a second row and fits $width dp', (tester) async {
        final handle = tester.ensureSemantics();
        final failed = withdrawalSaga(_withdrawal('Failed'));
        await tester.pumpWidget(_host(SagaLine(saga: failed), width: width));
        expect(tester.takeException(), isNull);
        expect(find.bySemanticsLabel(failed.describe()), findsOneWidget);
        final failedHeight = tester.getSize(find.byType(SagaLine)).height;

        await tester.pumpWidget(_host(SagaLine(saga: withdrawalSaga(_withdrawal('PayoutPending'))), width: width));
        final movingHeight = tester.getSize(find.byType(SagaLine)).height;
        expect(failedHeight, greaterThan(movingHeight + 40), reason: 'the failure has its own row');
        expect(tester.getSize(find.byType(SagaLine)).width, width);
        handle.dispose();
      });
    }

    test('a failure keeps the terminus it never reached, for the main row', () {
      final failed = withdrawalSaga(_withdrawal('Failed'));
      expect(failed.terminus, 'Paid');
      expect(
        failed.describe(),
        'Withdrawal line, at Failed, station 4 of 4, suspended, reason bank-declined, '
        'branched to Released',
      );
    });
  });

  testWidgets('Confirm dialog: ids in the mono face, amounts in the sans', (tester) async {
    await tester.pumpWidget(
      _host(
        Builder(
          builder: (context) => TextButton(
            onPressed: () => confirmOperation(
              context,
              title: 'Send?',
              details: [detail('Amount', 'amount-value'), machineDetail('Their wallet', 'wallet-id-value')],
              action: 'Send',
            ),
            child: const Text('open'),
          ),
        ),
      ),
    );
    await tester.tap(find.text('open'));
    await tester.pumpAndSettle();
    expect(tester.widget<Text>(find.text('wallet-id-value')).style?.fontFamily, WalletFonts.mono);
    expect(tester.widget<Text>(find.text('amount-value')).style?.fontFamily, isNot(WalletFonts.mono));
  });
}
