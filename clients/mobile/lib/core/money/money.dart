/// Amounts travel as whole poisha (minor units, 1 taka = 100 poisha) in `BDT`, the wallet's one currency.
///
/// The app never uses floating point for money: input is parsed digit by digit into an `int`.
const _takaSign = '৳'; // ৳

/// Formats minor units as taka, e.g. `123450` → `৳1,234.50`, `-500` → `-৳5.00`.
String formatTaka(int minorUnits) {
  final negative = minorUnits < 0;
  final absolute = minorUnits.abs();
  final whole = absolute ~/ 100;
  final fraction = (absolute % 100).toString().padLeft(2, '0');
  return '${negative ? '-' : ''}$_takaSign${_groupThousands(whole)}.$fraction';
}

/// Formats a signed ledger amount with an explicit `+` for credits.
String formatSignedTaka(int minorUnits) => minorUnits > 0 ? '+${formatTaka(minorUnits)}' : formatTaka(minorUnits);

String _groupThousands(int value) {
  final digits = value.toString();
  final buffer = StringBuffer();
  for (var i = 0; i < digits.length; i++) {
    if (i > 0 && (digits.length - i) % 3 == 0) buffer.write(',');
    buffer.write(digits[i]);
  }
  return buffer.toString();
}

/// Parses what a user types in taka ("1,234.5", "৳ 20", "0.75") into minor units.
///
/// Returns `null` for anything that is not a positive amount with at most two decimals.
int? parseTaka(String input) {
  final cleaned = input.replaceAll(_takaSign, '').replaceAll(',', '').trim();
  final match = RegExp(r'^(\d{1,13})(?:\.(\d{0,2}))?$').firstMatch(cleaned);
  if (match == null) return null;
  final whole = int.parse(match.group(1)!);
  final fraction = int.parse((match.group(2) ?? '').padRight(2, '0'));
  final minor = whole * 100 + fraction;
  return minor > 0 ? minor : null;
}
