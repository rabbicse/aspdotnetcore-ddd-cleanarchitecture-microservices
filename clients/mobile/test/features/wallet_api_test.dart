import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/core/http/api_exception.dart';
import 'package:wallet_mobile/core/idempotency/idempotency_keys.dart';
import 'package:wallet_mobile/features/wallet/data/wallet_api.dart';
import 'package:wallet_mobile/features/wallet/domain/wallet_models.dart';

WalletApi _api(Future<http.Response> Function(http.Request) handler) =>
    WalletApi(ApiClient(httpClient: MockClient(handler), baseUrl: Uri.parse('http://wallet.test')));

http.Response _json(Object body, [int status = 200, Map<String, String> headers = const {}]) =>
    http.Response(jsonEncode(body), status, headers: {'content-type': 'application/json', ...headers});

const _wallet = {
  'walletId': 'w1',
  'customerId': 'c1',
  'balance': 150000,
  'availableBalance': 100000,
  'currency': 'BDT',
  'version': 3,
  'openedOn': '2026-12-16T09:00:00Z',
};

void main() {
  test('finds the wallet by customer id', () async {
    late Uri url;
    final wallet = await _api((request) async {
      url = request.url;
      return _json(_wallet);
    }).walletOfCustomer('c1');

    expect(url.path, '/api/wallets');
    expect(url.queryParameters['customerId'], 'c1');
    expect(wallet!.walletId, 'w1');
    expect(wallet.balance, 150000);
    expect(wallet.availableBalance, 100000);
    expect(wallet.held, 50000);
  });

  test('a wallet that is not open yet is null, not an error', () async {
    final wallet = await _api((_) async => _json({'title': 'Not Found', 'status': 404}, 404)).walletOfCustomer('c1');
    expect(wallet, isNull);
  });

  test('finds the signed-in user\'s own wallet', () async {
    late Uri url;
    final wallet = await _api((request) async {
      url = request.url;
      return _json(_wallet);
    }).myWallet();

    expect(url.path, '/api/wallets/me');
    expect(url.queryParameters, isEmpty);
    expect(wallet!.walletId, 'w1');
  });

  test('no wallet of their own yet is null, not an error', () async {
    final wallet = await _api((_) async => _json({'title': 'Not Found', 'status': 404}, 404)).myWallet();
    expect(wallet, isNull);
  });

  test('reads the ledger', () async {
    final ledger = await _api((request) async {
      expect(request.url.path, '/api/wallets/w1/ledger');
      expect(request.url.queryParameters['limit'], '50');
      return _json([
        {'entryId': 'e1', 'postingId': 'p1', 'kind': 'TopUp', 'amount': 100000, 'createdOn': '2026-12-16T09:01:00Z'},
        {
          'entryId': 'e2',
          'postingId': 'p2',
          'kind': 'TransferOut',
          'amount': -2500,
          'createdOn': '2026-12-16T09:02:00Z',
        },
      ]);
    }).ledger('w1');

    expect(ledger.map((e) => e.amount), [100000, -2500]);
    expect(ledger.last.label, 'Transfer out');
  });

  test('reads a page of transfers, sent and received', () async {
    late Uri url;
    final transfers = await _api((request) async {
      url = request.url;
      return _json([
        {
          'transferId': 'tr2',
          'fromWalletId': 'w1',
          'toWalletId': 'w2',
          'amount': 2500,
          'currency': 'BDT',
          'status': 'Rejected',
          'rejectionReason': 'amount-over-limit',
          'createdOn': '2026-12-16T09:02:00Z',
        },
        {
          'transferId': 'tr1',
          'fromWalletId': 'w3',
          'toWalletId': 'w1',
          'amount': 1000,
          'currency': 'BDT',
          'status': 'Screening',
          'createdOn': '2026-12-16T09:01:00Z',
        },
      ]);
    }).transfers('w1', limit: 20, offset: 40);

    expect(url.path, '/api/wallets/w1/transfers');
    expect(url.queryParameters, {'limit': '20', 'offset': '40'});
    expect(transfers.map((t) => t.transferId), ['tr2', 'tr1']);
    expect(transfers.first.isSentFrom('w1'), isTrue);
    expect(transfers.first.outcome, OperationStatus.failed);
    expect(transfers.first.rejectionReason, 'amount-over-limit');
    expect(transfers.first.createdOn, DateTime.utc(2026, 12, 16, 9, 2));
    expect(transfers.last.isSentFrom('w1'), isFalse);
    expect(transfers.last.outcome, OperationStatus.inProgress);
  });

  test('reads a page of withdrawals; the first page by default', () async {
    late Uri url;
    final withdrawals = await _api((request) async {
      url = request.url;
      return _json([
        {
          'withdrawalId': 'wd1',
          'walletId': 'w1',
          'amount': 100000,
          'currency': 'BDT',
          'status': 'Failed',
          'failureReason': 'bank-declined',
          'createdOn': '2026-12-16T09:00:00Z',
        },
      ]);
    }).withdrawals('w1');

    expect(url.path, '/api/wallets/w1/withdrawals');
    expect(url.queryParameters, {'limit': '50', 'offset': '0'});
    expect(withdrawals.single.outcome, OperationStatus.failed);
    expect(withdrawals.single.failureReason, 'bank-declined');
  });

  test('a history page outside the allowed range is a 400', () async {
    final api = _api((_) async => _json({'title': 'Bad Request', 'status': 400}, 400));
    await expectLater(api.transfers('w1', limit: 501), throwsA(isA<ApiException>()));
  });

  test('a top-up sends the amount in minor units and the Idempotency-Key, and is accepted (202)', () async {
    late http.Request seen;
    final result = await _api((request) async {
      seen = request;
      return _json({'topUpId': 't1', 'status': 'Pending'}, 202);
    }).topUp('w1', amount: 123450, idempotencyKey: 'k-1');

    expect(seen.method, 'POST');
    expect(seen.url.path, '/api/wallets/w1/top-ups');
    expect(seen.headers['Idempotency-Key'], 'k-1');
    expect(jsonDecode(seen.body), {'amount': 123450});
    expect(result.topUpId, 't1');
    expect(result.status, 'Pending');
    expect(result.replayed, isFalse);
  });

  test('a replayed top-up is recognised from the Idempotency-Replayed header', () async {
    final result = await _api(
      (_) async => _json({'topUpId': 't1', 'status': 'Pending'}, 202, {'idempotency-replayed': 'true'}),
    ).topUp('w1', amount: 500, idempotencyKey: 'k-1');
    expect(result.replayed, isTrue);
  });

  test('a top-up is read back with its status', () async {
    late http.Request seen;
    final topUp = await _api((request) async {
      seen = request;
      return _json({
        'topUpId': 't1',
        'walletId': 'w1',
        'amount': 500,
        'currency': 'BDT',
        'status': 'Declined',
        'declineReason': 'card-declined',
      });
    }).topUpStatus('t1');
    expect(seen.url.path, '/api/top-ups/t1');
    expect(topUp.outcome, OperationStatus.failed);
    expect(topUp.declineReason, 'card-declined');
  });

  test('retrying a top-up after a dropped connection reuses the Idempotency-Key', () async {
    final keysSent = <String?>[];
    var calls = 0;
    final api = _api((request) async {
      keysSent.add(request.headers['Idempotency-Key']);
      if (++calls == 1) throw http.ClientException('connection reset');
      return _json({'topUpId': 't1', 'status': 'Pending'}, 202);
    });
    final keys = IdempotencyKeys();

    Future<TopUpAccepted> attempt() =>
        keys.run(('w1', 500), (key) => api.topUp('w1', amount: 500, idempotencyKey: key));

    await expectLater(attempt(), throwsA(isA<NetworkException>()));
    await attempt();
    await attempt(); // a new top-up of the same amount after success: a new key

    expect(keysSent[0], isNotNull);
    expect(keysSent[1], keysSent[0]);
    expect(keysSent[2], isNot(keysSent[0]));
  });

  test('starts a transfer and follows its status', () async {
    final api = _api((request) async {
      if (request.method == 'POST') {
        expect(request.url.path, '/api/transfers');
        expect(request.headers['Idempotency-Key'], 'k-2');
        expect(jsonDecode(request.body), {'fromWalletId': 'w1', 'toWalletId': 'w2', 'amount': 2500});
        return _json({'transferId': 'tr1', 'status': 'Screening'}, 202);
      }
      expect(request.url.path, '/api/transfers/tr1');
      return _json({
        'transferId': 'tr1',
        'fromWalletId': 'w1',
        'toWalletId': 'w2',
        'amount': 2500,
        'currency': 'BDT',
        'status': 'Rejected',
        'rejectionReason': 'limit-exceeded',
        'createdOn': '2026-12-16T09:00:00Z',
        'updatedOn': '2026-12-16T09:00:02Z',
      });
    });

    final id = await api.startTransfer(fromWalletId: 'w1', toWalletId: 'w2', amount: 2500, idempotencyKey: 'k-2');
    final transfer = await api.transfer(id);

    expect(transfer.outcome, OperationStatus.failed);
    expect(transfer.rejectionReason, 'limit-exceeded');
  });

  test('not enough balance for a transfer is a 409', () async {
    final api = _api((_) async => _json({'title': 'Conflict', 'status': 409, 'detail': 'Insufficient funds.'}, 409));
    await expectLater(
      api.startTransfer(fromWalletId: 'w1', toWalletId: 'w2', amount: 1, idempotencyKey: 'k'),
      throwsA(isA<ApiException>().having((e) => e.isConflict, 'isConflict', isTrue)),
    );
  });

  test('starts a withdrawal and follows its status', () async {
    final api = _api((request) async {
      if (request.method == 'POST') {
        expect(jsonDecode(request.body), {'walletId': 'w1', 'amount': 1000, 'bankAccountRef': 'FLAKY-1'});
        return _json({'withdrawalId': 'wd1', 'status': 'PayoutPending'}, 202);
      }
      return _json({
        'withdrawalId': 'wd1',
        'walletId': 'w1',
        'amount': 1000,
        'currency': 'BDT',
        'status': 'PayoutPending',
      });
    });

    final id = await api.startWithdrawal(walletId: 'w1', amount: 1000, bankAccountRef: 'FLAKY-1', idempotencyKey: 'k');
    final withdrawal = await api.withdrawal(id);

    expect(withdrawal.outcome, OperationStatus.inProgress);
  });
}
