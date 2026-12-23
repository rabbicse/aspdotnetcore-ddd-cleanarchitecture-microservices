import '../../../core/saga/saga.dart';
import 'customer.dart';

/// KYC as a line: Registered → Screening → Verified | Rejected.
const kycStations = ['Registered', 'Screening', 'Verified'];

const plannedKyc = SagaState.planned(line: TransitLine.identity, stations: kycStations);

/// Maps what KYC's read side reports. `null` (the read model has not caught up with the registration yet) is the
/// first station; `Pending` is screening (the name check runs asynchronously in Screening).
SagaState kycSaga(Customer? customer) => switch (customer?.status) {
  null => const SagaState(line: TransitLine.identity, stations: kycStations, current: 0, outcome: SagaOutcome.moving),
  KycStatus.verified => const SagaState(
    line: TransitLine.identity,
    stations: kycStations,
    current: 2,
    outcome: SagaOutcome.arrived,
  ),
  KycStatus.rejected => SagaState(
    line: TransitLine.identity,
    stations: const ['Registered', 'Screening', 'Rejected'],
    current: 2,
    outcome: SagaOutcome.suspended,
    reason: customer?.rejectionReason,
    terminus: kycStations.last,
  ),
  KycStatus.pending || KycStatus.unknown => const SagaState(
    line: TransitLine.identity,
    stations: kycStations,
    current: 1,
    outcome: SagaOutcome.moving,
  ),
};
