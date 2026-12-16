/// Asks [fetch] every [interval] and emits each answer until [isDone] says the state is final.
///
/// Used for state that changes asynchronously on the server (eventual consistency, sagas). A failed fetch is emitted
/// as a stream error and polling carries on, so a flaky network does not stop the screen from catching up.
/// Cancelling the subscription (leaving the screen) stops polling.
Stream<T> poll<T>(Future<T> Function() fetch, {required Duration interval, bool Function(T value)? isDone}) async* {
  while (true) {
    try {
      final value = await fetch();
      yield value;
      if (isDone != null && isDone(value)) return;
    } catch (error, stackTrace) {
      yield* Stream<T>.error(error, stackTrace);
    }
    await Future<void>.delayed(interval);
  }
}
