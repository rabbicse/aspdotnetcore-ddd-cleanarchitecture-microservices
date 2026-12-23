/// The transit model behind every progress display: an operation is a line with named stations (real backend
/// states), a current station and an outcome. Pure Dart, so the state mapping is unit tested without widgets.
library;

/// The four lines of the network; each has one colour (see `WalletColors.line`).
enum TransitLine {
  /// Money in: top-ups and transfers received (green).
  moneyIn('Money in'),

  /// Transfers sent (amber).
  transfer('Transfer'),

  /// Withdrawals to a bank (blue).
  withdrawal('Withdrawal'),

  /// Identity: KYC registration and screening (plum, pink on dark).
  identity('Identity');

  const TransitLine(this.label);

  final String label;
}

/// Where the train is: still moving, arrived at the terminus, or suspended (rejected, declined, failed).
enum SagaOutcome { moving, arrived, suspended }

/// One operation drawn as a line.
class SagaState {
  const SagaState({
    required this.line,
    required this.stations,
    required this.current,
    required this.outcome,
    this.branch,
    this.reason,
    this.terminus,
  });

  /// The route before departure: every station still ahead (e.g. on a form, before anything is sent).
  const SagaState.planned({required this.line, required this.stations})
    : current = -1,
      outcome = SagaOutcome.moving,
      branch = null,
      reason = null,
      terminus = null;

  final TransitLine line;

  /// The station names, first to terminus.
  final List<String> stations;

  /// The index of the station reached (`-1`: not departed yet).
  final int current;
  final SagaOutcome outcome;

  /// The compensation station a failure branches off to (e.g. `Released` for a hold given back), or `null`.
  final String? branch;

  /// The reason code of a suspension, when the server gave one.
  final String? reason;

  /// On a suspension, the main line's terminus that was never reached (e.g. `Paid`): the saga line still draws it,
  /// ahead, above the failure branch. [stations] ends with the failure itself (e.g. `Failed`).
  final String? terminus;

  bool get isFinal => outcome != SagaOutcome.moving;

  /// The current station's name, or `null` before departure.
  String? get currentStation => current < 0 ? null : stations[current];

  /// A sentence for screen readers, e.g. `Transfer line, at Screening, station 3 of 4, moving`.
  String describe() {
    final at = currentStation;
    final where = at == null ? 'not departed' : 'at $at, station ${current + 1} of ${stations.length}';
    final state = switch (outcome) {
      SagaOutcome.moving => current < 0 ? 'route ${stations.join(', ')}' : 'moving',
      SagaOutcome.arrived => 'arrived',
      SagaOutcome.suspended => [
        'suspended',
        if (reason != null) 'reason $reason',
        if (branch != null) 'branched to $branch',
      ].join(', '),
    };
    return '${line.label} line, $where, $state';
  }

  @override
  bool operator ==(Object other) =>
      other is SagaState &&
      other.line == line &&
      other.current == current &&
      other.outcome == outcome &&
      other.branch == branch &&
      other.reason == reason &&
      other.terminus == terminus &&
      _sameStations(other.stations, stations);

  @override
  int get hashCode => Object.hash(line, current, outcome, branch, reason, terminus, Object.hashAll(stations));

  @override
  String toString() => 'SagaState(${describe()})';
}

bool _sameStations(List<String> a, List<String> b) {
  if (a.length != b.length) return false;
  for (var i = 0; i < a.length; i++) {
    if (a[i] != b[i]) return false;
  }
  return true;
}
