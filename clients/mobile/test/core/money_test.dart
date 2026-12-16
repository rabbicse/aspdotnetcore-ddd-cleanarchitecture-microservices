import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/money/money.dart';

void main() {
  group('formatTaka', () {
    test('formats minor units as taka with grouping and two decimals', () {
      expect(formatTaka(123450), '৳1,234.50');
      expect(formatTaka(0), '৳0.00');
      expect(formatTaka(5), '৳0.05');
      expect(formatTaka(100), '৳1.00');
      expect(formatTaka(99999999), '৳999,999.99');
      expect(formatTaka(123456789012), '৳1,234,567,890.12');
    });

    test('puts the sign before the currency symbol', () {
      expect(formatTaka(-500), '-৳5.00');
      expect(formatSignedTaka(500), '+৳5.00');
      expect(formatSignedTaka(-500), '-৳5.00');
    });
  });

  group('parseTaka', () {
    test('parses taka into minor units without floating point', () {
      expect(parseTaka('1234.50'), 123450);
      expect(parseTaka('1,234.5'), 123450);
      expect(parseTaka(' 20 '), 2000);
      expect(parseTaka('৳ 0.75'), 75);
      expect(parseTaka('0.1'), 10);
      expect(parseTaka('19.99'), 1999);
      expect(parseTaka('5.'), 500);
    });

    test('refuses zero, negatives, extra decimals and text', () {
      for (final input in ['', '0', '0.00', '-5', '1.234', 'abc', '1e3', '.5', '1..2']) {
        expect(parseTaka(input), isNull, reason: input);
      }
    });

    test('round-trips with formatTaka', () {
      for (final minor in [1, 99, 100, 123450, 5000000]) {
        expect(parseTaka(formatTaka(minor)), minor);
      }
    });
  });
}
