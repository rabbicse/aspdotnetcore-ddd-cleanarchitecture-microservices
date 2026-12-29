# Posts for the videos

To paste, copy from the plain-text files in [posts/](posts/), never from this page rendered as Markdown (it joins lines) (one per post, `•` bullets, YouTube title, description and tags apart): LinkedIn, Facebook, X and YouTube show text as typed, so the Markdown here would show up as `-` and `**`. Keep this file and those in step.

- **YouTube, main video:** `digital-wallet-full-30min-4k.mp4` (37:10), subtitles `digital-wallet-full-30min.srt`. On YouTube: https://youtu.be/ORz2db3ZdAg
- **YouTube short version, LinkedIn, Facebook, X:** `digital-wallet-short-4k.mp4` or `-1080p.mp4` (5:48), subtitles `digital-wallet-short.srt`. On YouTube: https://youtu.be/vWdNPD1XjgU

## LinkedIn

How do you design a digital wallet that keeps going when a service dies, and grows when more people come?

In May 2024 I made the first commit on that question: a single KYC service. Today it is an open-source proof of concept: an architectural skeleton that runs end to end, not a finished product. This video is its system design.

Resilient:

- Services talk to each other only through Kafka. If one is down, payments wait, and nothing is lost
- An outbox, an inbox and idempotency keys: a message can arrive twice, but it counts once
- Sagas that compensate: if the bank declines, the hold is released

Scalable:

- APIs that keep nothing in memory, and workers that share Kafka partitions
- I measured it: one copy of the screening worker checked 87 payments a second, three copies 142. The fourth added nothing, because there are three partitions
- My first try gave no speed-up at all. The video shows why

Then I killed one of three workers with ten payments a second coming in. 63% of the payments after that did not notice. The others waited, 45 seconds at most. All 450 finished, none twice.

Inside: 8 services in ASP.NET Core / .NET 10 and 3 in Go, DDD, Clean Architecture, CQRS, event sourcing, distributed caching on DistCache and sign-in on Chabi (two projects I wrote in Go), with web (Next.js) and mobile (Flutter) apps.

To be clear: it is a proof of concept, not a product and not a bank. Some parts are still missing, the money, the card gateway and the bank are fake, and everything was measured on one desktop computer.

Watch the 6-minute video: https://youtu.be/vWdNPD1XjgU

The code is open source: link in the first comment.

Which part would you have built differently?

#systemdesign #microservices #dotnet #golang #kafka #ddd #eventsourcing

First comment (posted right after): Code: https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices

## Facebook

System design of a digital wallet: how do you keep it running when a service dies, and make it grow when more people come?

Two videos walk through the system design of an open-source digital wallet. It is a proof of concept: an architectural skeleton that runs end to end, not a finished product and not a bank.

The design, in short:
• Microservices that talk only through Kafka, each with its own database
• An outbox and an inbox on every service, so no message is lost or handled twice
• Sagas that hold the money and release it when the bank says no
• Idempotency at every layer: 50 identical payments at once make 1 transfer
• Workers that scale with Kafka partitions, from 1 copy to 4

Then I tested the design: ten payments a second, and I killed one of the three workers. 450 of 450 payments finished, none counted twice.

Built with .NET 10, Go and Kafka, plus a web app (Next.js) and a mobile app (Flutter). Everything was measured on one desktop computer, and the money is fake.

▶️ Full system design (35 min): https://youtu.be/ORz2db3ZdAg
▶️ Short version (6 min): https://youtu.be/vWdNPD1XjgU
💻 Code: https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices

Questions and ideas are welcome in the comments.

#systemdesign #softwarearchitecture #microservices #distributedsystems #kafka #dotnet #golang

## X

System design of a digital wallet, in microservices. A proof of concept, not a product.

I killed 1 of 3 workers under load. 63% of later payments didn't notice, the rest waited 45 s at most. 450 of 450 done, none twice.

.NET 10, Go, Kafka. Open source:
https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices

## YouTube (37 minutes)

**Title:** System Design of a Digital Wallet System: Microservices with .NET 10, Go and Kafka

**Description:** The system design of an open-source digital wallet, from the requirements to the measurements. It is a proof of concept: an architectural skeleton that runs, not a finished product. First a short look at the product, recorded live on the running system. Then the architecture, one layer at a time: Clean Architecture and DDD, CQRS and event sourcing, Kafka with an outbox and an inbox, sagas and idempotency. Then the two big tests: I break it on purpose, to see what happens to the money, and I run one, two, three and four copies of a worker, to see if it really scales.

Every number in the video was measured on one desktop computer (Intel i7-4790). For the second scaling round, the services that the test did not need were switched off. The money, the card gateway, the bank and the sanctions list are fake.

The 6-minute version: https://youtu.be/vWdNPD1XjgU
Code: https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices
DistCache: https://github.com/rabbicse/distcache
Chabi: https://github.com/rabbicse/chabi

0:00 The idea and the requirements
2:09 The product: web and mobile
5:23 System design
7:37 Inside a service: DDD and Clean Architecture
9:45 CQRS, event sourcing and caching
11:49 Kafka: outbox, inbox, dead letters
13:57 Sagas
16:24 Idempotency
17:54 Resilience: breaking it on purpose
19:36 Scaling: copies of a worker, then database shards
25:16 Finding a name: search and change data capture
26:45 The ledger
27:53 Three services in Go
29:38 Security
31:50 Tracing, dashboards and alerts
33:44 Tests
35:11 Run it yourself, and the whole design on one page

## YouTube (6 minutes)

**Title:** System Design of a Digital Wallet System: I killed 1 of 3 workers mid-payment

**Description:** Six minutes of system design: a digital wallet in microservices that can grow, and that keeps going when something breaks. The requirements, the whole system, outbox, inbox and saga, fifty identical payments at once, a service that goes down in the middle of a payment, one to four copies of a worker, and one payment traced across ten processes. It is a proof of concept, not a finished product, and the money is fake.

The full 37-minute version: https://youtu.be/ORz2db3ZdAg
Code: https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices

0:00 The idea and the requirements
0:51 The product
1:06 System design
2:06 Nothing lost, nothing counted twice
3:00 Resilience
3:37 Scaling
5:23 Proof

## Hacker News, Reddit, dev.to

- **Hacker News:** [posts/hackernews.txt](posts/hackernews.txt): a Show HN title, the GitHub link as URL, and a first comment to post yourself right away.
- **Reddit:** [posts/reddit.txt](posts/reddit.txt): one text post each for r/dotnet, r/softwarearchitecture and r/microservices, a few days apart, pasted in Markdown mode.
- **dev.to:** [posts/devto.md](posts/devto.md): the Medium article with dev.to front matter, the 35-minute film embedded and a cover image. On dev.to, choose Create Post, switch the editor to Markdown, and paste the whole file. It starts as a draft (`published: false`). If the Medium article is already out, add `canonical_url: <its URL>` to the front matter so search engines count Medium as the original.
