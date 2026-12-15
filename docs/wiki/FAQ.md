# FAQ

**Is this production-ready?**
It is production-*style*: real patterns, tests and operational concerns. Authentication is not wired up yet (see
[[Roadmap]]), so do not expose it publicly as is.

**Why does the domain not use MediatR or a shared kernel package?**
So the domain depends on nothing. Domain events are plain objects; the infrastructure wraps them for dispatch. A test
fails the build if the domain gains a package reference.

**Why is a `GET` sometimes 404 right after a `POST`?**
The read model is eventually consistent. See [[CQRS and Read Models]].

**Why SQL Server and MongoDB and Redis? Isn't that a lot?**
Each demonstrates a pattern: a transactional write model, a denormalized read model and a cache. In your system, pick
what your load needs; the ports make swapping a local change. PostgreSQL support for the write side is on the way.

**How do I add a new use case?**
Add a command or query with its handler and validator under `UseCases/<Feature>`, add an endpoint, and add a test in
`CustomersApiTests`. Put business rules in the aggregate, never in the handler.

**How do I add a database migration?**
`dotnet ef migrations add <Name> --project src/Infrastructures/KYC.Write.MsSql.Infrastructure --startup-project src/Presentation/KYC.API`.
A unit test fails if the model changes without a migration.

**Where do secrets go?**
In `.env` (git-ignored), user-secrets or environment variables, never in `appsettings*.json`.
