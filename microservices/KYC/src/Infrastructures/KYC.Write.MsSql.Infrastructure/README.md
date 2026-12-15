# SQL Server write store

The SQL Server provider of the write side: `UseSqlServer` and the SQL Server migrations. The `DbContext`, mappings,
repository, unit of work and outbox live in `KYC.Write.Infrastructure`. Selected with `Database:Provider=SqlServer`
and `ConnectionStrings:SqlConnection`.

## Add a migration (from microservices/KYC)

The startup project builds the context from configuration, so select SQL Server for the design-time host:

```
dotnet tool install --global dotnet-ef
Database__Provider=SqlServer dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.Write.MsSql.Infrastructure \
  --startup-project src/Presentation/KYC.API
```

Add the same migration for PostgreSQL (see `KYC.Write.Postgres.Infrastructure/README.md`); the
`The_migrations_are_up_to_date_with_the_model` unit tests fail until both providers have it.
