---
title: "I built a digital wallet in microservices, then tried to break it"
published: false
description: "The system design of a scalable, resilient digital wallet in .NET 10, Go and Kafka, and the numbers I measured when I tried to break it."
tags: systemdesign, microservices, dotnet, kafka
cover_image: https://raw.githubusercontent.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/master/docs/promo/thumbnails/youtube-full-30min.jpg
---

*The system design of a scalable, resilient wallet in .NET 10, Go and Kafka: what held, what didn't, and the numbers I measured.*

{% embed https://youtu.be/ORz2db3ZdAg %}

Most microservices examples stop exactly where the hard part begins. They show a few services and a message broker, and they never show the message that arrives twice, the process that dies between two lines of code, or the bank that simply does not answer.

So in May 2024 I started with one service and one question: what does a real one look like? It grew into eight services in ASP.NET Core, three in Go, a Next.js web app and a Flutter mobile app. It is open source, and it is a **proof of concept**: an architectural skeleton that runs end to end, not a finished product. The money, the card gateway, the bank and the sanctions list are fake. The engineering problems are real.

Every number in this post was measured on one old desktop computer (an Intel i7-4790).

## What the design has to survive

Before the boxes and arrows, the requirements:

- **Correct.** Money never disappears, and it never moves twice.
- **Resilient.** When one service is down, a payment may wait, but it must not get lost.
- **Scalable.** When more people arrive, you start more copies, and you rewrite nothing.
- **Explainable.** When somebody asks "where is my payment?", there is an answer.

Everything below exists because one of those four can go wrong.

## The whole system

Every request enters through one YARP gateway. Behind it:

- **KYC** knows who you are (event-sourced).
- **Screening** checks names against a sanctions list.
- **Wallet** holds the money, in a double-entry ledger.
- **Payout** talks to the bank.
- **Accounting** keeps the company's books.
- **Notification** writes the emails.
- **Partners** plays the outside world: a card network, and a bank that fails on purpose.

Three Go services listen to the same events: **Audit**, **Analytics** and **Realtime** (live updates over WebSocket). Sign-in is handled by Chabi, an identity server I wrote in Go.

They are connected by exactly one thing: **Kafka**. No service calls another one directly. If Wallet called Screening over HTTP, Screening's bad day would become Wallet's bad day. With Kafka in the middle, Wallet writes down what it needs and gets on with its work; when Screening comes back, the message is waiting.

Each service also has its own PostgreSQL database with its own login, so Wallet cannot read KYC's tables even by accident. That sounds strict, but it buys freedom: a team can change its own tables on a Tuesday afternoon and nobody else has to know.

## The bug in almost every event-driven demo

You save to the database, and then you publish a message. Now imagine the process dies between those two lines. The database says *paid*, and nobody else will ever hear about it. There is not even an error to find.

**The outbox.** The change and its message are saved in the same transaction, in the same database. A small relay reads the table and sends each message to Kafka, a few tenths of a second later. If the relay dies, the row is still there. A message can be late, or it can arrive twice, but it cannot disappear.

**The inbox.** Because a message can arrive twice, the receiver saves the id of each message together with its own change, and skips an id it has seen. I tested it: I took one real event and sent twenty more copies of it to Kafka. The balances did not move, and the ledger did not grow by a single row.

A message that can never be processed is retried with growing waits, and after five attempts it goes to a dead letter topic with the reason. One bad message never blocks the ones behind it, and it is not thrown away either.

## One payment, many databases: sagas

The transfer lives in one database, the screening in another, the bank payment in a third. You cannot wrap them in one transaction, so you use a **saga**: small steps, each of which can be undone. This project uses both kinds.

- **Opening a wallet is choreography.** KYC announces a new customer, Screening checks the name, KYC marks the customer verified, Wallet opens a wallet, Notification sends a welcome email. Nobody gives an order.
- **A transfer is orchestrated, and Wallet leads.** It places a hold, asks Screening, and waits without blocking anything. Yes: the hold is captured and both wallets change in one transaction. No, or no answer within ten minutes: the hold is released.

The part I like most is the bank. Payout asks the bank to pay ৳6,000 and nothing comes back. Did the bank pay or not? You do not know. If you call it a failure and return the money, the customer might be paid twice. So Payout never guesses: it asks again with exactly the same key, waiting a little longer each time, and only a real answer ends the story. **A timeout is not a failure.**

## Pressing the button twice

Every creating request carries an `Idempotency-Key`. The same request again returns the same transfer, with a header that says it is a replay. The same key with a different amount is refused, because that is probably a bug in the client.

Then the races:

- **50 identical requests at the same instant:** 45 got the same answer, 5 were told somebody was already working on it. Exactly one transfer; ৳1,000 moved once.
- **20 different ৳1,000 payments from a wallet holding ৳5,000:** 5 accepted, 15 refused. The wallet ended at exactly zero.

It holds because the same idea is used at three doors (requests carry a key, messages carry an id, the bank is asked with the same key), and behind all of them every wallet has a version number for optimistic concurrency.

## Pulling the plugs

- **Screening down.** I stopped the screening worker and sent a transfer anyway. It was accepted, the money went on hold, and it waited, with no error. With five transfers and a stopwatch, all five finished **3.4 seconds** after the worker came back.
- **Wallet worker killed mid-transfer.** Uncommitted work rolled back and the message stayed in Kafka. The new process needed **39 seconds**, because Kafka first has to notice the old one is gone, but the money moved once, and only once.
- **A bank having a bad day.** Unavailable, unavailable again, accepted on the third attempt. Paid once.

Things got slow, but nothing got lost and nothing happened twice. That is the idea behind all these patterns: if doing something again is always safe, then doing it again is how you repair things.

## Does it scale? My first try said no

The APIs keep no sessions and no locks in memory, so any copy can answer any request, and PgBouncer lets hundreds of connections share a small pool. The workers share Kafka partitions; every topic has three.

**Round one was a failure.** 600 payments waiting, one screening worker checking about 35 a second. I started a second copy, a third, a fourth, and almost nothing happened. Two reasons: Kafka assigns partitions by number, not by traffic, so the second copy got a topic where nothing was going on; and the whole system ran on one desktop whose processor was already full.

**Round two:** workers that read only the busy topic, and everything the test did not need switched off. One copy checked **87** payments a second, two **107**, three **142**. The fourth added nothing, because there are only three partitions, exactly as the design said. And then the wallet worker became the slow one. Scaling is never finished; it just moves.

**Copies also make you harder to break.** Three workers, ten payments a second, and after twelve seconds I killed one and did not restart it. **63%** of the payments after that did not notice. The rest waited at most 45 seconds for Kafka to hand their partition to a live worker. **450 of 450** finished, none counted twice.

## Inside one service

Each .NET service follows Clean Architecture with DDD: the domain holds the rules and knows nothing about databases or the web, and a test fails if it ever depends on anything outside. Value objects do a lot of work (money is always whole poisha with a currency; a birth date can never be tomorrow). KYC is event-sourced on EventStoreDB, with CQRS read models in MongoDB, Elasticsearch for search, and a distributed cache in front (DistCache, another project of mine). Under load, half of those reads took under 2 ms.

Why Go for three services? They only listen: lots of small messages, very few rules. While I recorded, the .NET services used 95–200 MB each and the Go services about 10 MB each. Different jobs, so not a fair race, but a good fit for a small listener.

## Where is my payment?

The trace id is saved in the outbox, travels in the Kafka header, and the consumer picks it up, so one OpenTelemetry trace crosses the broker. One real transfer: **58 spans across 10 processes** in .NET and Go. The wallet answered in under a fifth of a second; the money moved at about one second. Half of all transfers were accepted within 8 ms and fully finished in about half a second.

The most useful alert is not on errors: it is the age of the oldest message in the outbox. In a system like this the dangerous failures are the quiet ones. Nothing crashes; something just never arrives.

## How I know it works

- 1,485 fast .NET tests and 99 Go tests, none failing; integration tests on real databases in containers.
- Nine end-to-end tests that play the whole story against the complete system, in 24 seconds, and check that every wallet's ledger adds up to its balance.
- A k6 load test on KYC: 19,000 requests, none failed, 95% of reads under 8 ms.

## Honestly

It is a lot to run. For a small team, one well-built application is usually a better start. Some parts are still missing, and everything was measured on one desktop, not a cluster. But the patterns are real, and you do not have to take all of them. **Start with an outbox.** That alone will save you a bad night.

The code, with a four-line quick start, is on GitHub: [rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices). The film above is the full 35-minute tour; if you only have six minutes, watch [the short version](https://youtu.be/vWdNPD1XjgU). If it helps you, leave a star, or better, open an issue and tell me what you would have done differently.

