import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/polling/poll.dart';
import '../../../core/storage/key_value_store.dart';
import '../../auth/application/auth_controller.dart';
import '../domain/customer.dart';

/// The KYC customer id of whoever uses the app; `null` until they register.
///
/// Without login it lives only on the device. Signed in, it is looked up with `GET /api/customers/me` the first time
/// and then remembered (it is forgotten on sign-out).
final customerIdProvider = AsyncNotifierProvider<CustomerIdController, String?>(CustomerIdController.new);

class CustomerIdController extends AsyncNotifier<String?> {
  @override
  Future<String?> build() async {
    final requiresLogin = ref.watch(appConfigProvider).requiresLogin;
    final session = await ref.watch(authControllerProvider.future);
    if (requiresLogin && session == null) return null;

    final store = ref.read(keyValueStoreProvider);
    final saved = await store.read(StoreKeys.customerId);
    if (saved != null || !requiresLogin) return saved;

    final me = await ref.read(kycApiProvider).me();
    if (me != null) await store.write(StoreKeys.customerId, me.id);
    return me?.id;
  }

  /// `POST /api/customers`; throws an `ApiException` with the validation messages on a `400`.
  Future<void> register(NewCustomer customer) async {
    final id = await ref.read(kycApiProvider).register(customer);
    await ref.read(keyValueStoreProvider).write(StoreKeys.customerId, id);
    state = AsyncData(id);
  }

  /// Without login: start over as a new customer (handy in demos).
  Future<void> forget() async {
    await ref.read(keyValueStoreProvider).delete(StoreKeys.customerId);
    state = const AsyncData(null);
  }
}

/// The customer's KYC record, polled until verification is decided.
///
/// `null` while KYC's read model has not caught up with the registration yet (eventual consistency).
final customerProvider = StreamProvider.autoDispose.family<Customer?, String>((ref, customerId) {
  final kyc = ref.watch(kycApiProvider);
  final config = ref.watch(appConfigProvider);
  return poll(
    () => config.requiresLogin ? kyc.me() : kyc.customer(customerId),
    interval: config.pollInterval,
    isDone: (customer) => customer != null && customer.status.isFinal,
  );
});
