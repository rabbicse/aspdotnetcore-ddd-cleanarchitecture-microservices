# PostgreSQL write store

The PostgreSQL provider of the write side (the default): `UseNpgsql` and the PostgreSQL migrations. The `DbContext`,
mappings, repository, unit of work and outbox live in `KYC.Write.Infrastructure`. Selected with
`Database:Provider=Postgres` (or no setting) and `ConnectionStrings:PostgresConnection`.

## PgBouncer

The connection string normally points at PgBouncer in transaction pooling mode. Add `No Reset On Close=true` and keep
`Max Auto Prepare=0` (the default) unless PgBouncer 1.21+ has `max_prepared_statements` set. The write side holds no
session state. Prefer to apply migrations against PostgreSQL directly (or a session-mode pool): they are a
multi-statement DDL job and gain nothing from transaction pooling. See docs/configuration.md.

## Add a migration (from microservices/KYC)

```
dotnet tool install --global dotnet-ef
dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.Write.Postgres.Infrastructure \
  --startup-project src/Presentation/KYC.API
```

Add the same migration for SQL Server (see `KYC.Write.MsSql.Infrastructure/README.md`).
