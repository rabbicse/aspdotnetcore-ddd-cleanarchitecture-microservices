# FAQ

**Is this production-ready?**
It is production-*style*: real patterns, tests and operational concerns. Authentication (Chabi tokens) is off by default
and only on with the `identity` overlay, so do not expose the stack publicly as is (see [[Roadmap]]).

**Why does the domain not use MediatR or a shared kernel package?**
So the domain depends on nothing. Domain events are plain objects; the infrastructure wraps them for dispatch. A test
fails the build if the domain gains a package reference.

**Why is a `GET` sometimes 404 right after a `POST`?**
The read model is eventually consistent. See [[CQRS and Read Models]].

**Why a relational database, MongoDB and a cache? Isn't that a lot?**
Each demonstrates a pattern: a transactional write model, a denormalized read model and a cache. In your system, pick
what your load needs; the ports make swapping a local change. The write side already runs on PostgreSQL or SQL Server, chosen by `Database:Provider`.

**How do I add a new use case?**
Add a command or query with its handler and validator under `UseCases/<Feature>`, add an endpoint, and add a test in
`CustomersApiTests`. Put business rules in the aggregate, never in the handler.

**How do I add a database migration?**
Add one per write provider: `dotnet ef migrations add <Name> --project src/Infrastructures/KYC.Write.Postgres.Infrastructure --startup-project src/Presentation/KYC.API`,
then the same with `Database__Provider=SqlServer` and `KYC.Write.MsSql.Infrastructure`. A unit test per provider fails if the
model changes without a migration.

**Where do secrets go?**
In `devops/.env` (git-ignored), user-secrets or environment variables, never in `appsettings*.json`.
