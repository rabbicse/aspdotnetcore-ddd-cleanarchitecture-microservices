namespace Accounting.Infrastructure.Persistence;

/// <summary>
/// The database's own guards over the ledger (PostgreSQL), installed by the initial migration: whatever writes to the
/// database, through this service or by hand, cannot unbalance an entry or change history.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Append-only.</b> <c>journal_entries</c>, <c>journal_lines</c>, <c>payout_outcomes</c> and
/// <c>wallet_balance_reports</c> reject UPDATE, DELETE and TRUNCATE (SQLSTATE 55000, <c>object_not_in_prerequisite_state</c>).
/// Corrections are reversing entries. The tables' owner could still drop a trigger: that is a schema change, which goes
/// through a reviewed migration.</item>
/// <item><b>Balanced.</b> A deferred constraint trigger checks every entry at commit: at least two lines, debits =
/// credits = the entry's amount, and every line with the entry's currency, effective time and (except a reversal's)
/// source id. A failure aborts the commit (SQLSTATE 23514, <c>check_violation</c>).</item>
/// </list>
/// </remarks>
public static class LedgerGuards
{
    public static readonly string[] AppendOnlyTables = ["journal_entries", "journal_lines", "payout_outcomes", "wallet_balance_reports"];

    public const string CreateFunctions = """
        CREATE OR REPLACE FUNCTION accounting_reject_change() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'accounting: % on % is not allowed: the ledger is append-only (post a reversal instead)', TG_OP, TG_TABLE_NAME
                USING ERRCODE = 'object_not_in_prerequisite_state';
        END
        $$;

        CREATE OR REPLACE FUNCTION accounting_check_entry_balanced() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            target_id uuid;
            entry record;
            debits bigint;
            credits bigint;
            line_count int;
            strays int;
        BEGIN
            -- Separate branches: NEW of journal_entries has no entry_id field.
            IF TG_TABLE_NAME = 'journal_entries' THEN
                target_id := NEW.id;
            ELSE
                target_id := NEW.entry_id;
            END IF;

            SELECT * INTO entry FROM journal_entries WHERE journal_entries.id = target_id;
            IF NOT FOUND THEN
                RAISE EXCEPTION 'accounting: journal line without entry %', target_id USING ERRCODE = 'check_violation';
            END IF;

            SELECT COALESCE(SUM(l.amount) FILTER (WHERE l.side = 'Debit'), 0),
                   COALESCE(SUM(l.amount) FILTER (WHERE l.side = 'Credit'), 0),
                   COUNT(*),
                   COUNT(*) FILTER (WHERE l.currency <> entry.currency OR l.effective_at <> entry.effective_at
                                       OR (entry.kind <> 'reversal' AND l.source_id <> entry.source_id))
              INTO debits, credits, line_count, strays
              FROM journal_lines AS l WHERE l.entry_id = entry.id;

            IF line_count < 2 OR debits <> credits OR debits <> entry.amount OR strays > 0 THEN
                RAISE EXCEPTION 'accounting: entry % does not balance (% lines, debits %, credits %, amount %, % stray lines)',
                    entry.id, line_count, debits, credits, entry.amount, strays
                    USING ERRCODE = 'check_violation';
            END IF;
            RETURN NULL;
        END
        $$;
        """;

    public const string DropFunctions = """
        DROP FUNCTION IF EXISTS accounting_check_entry_balanced();
        DROP FUNCTION IF EXISTS accounting_reject_change();
        """;

    public static string CreateTriggers()
    {
        var sql = new System.Text.StringBuilder();
        foreach (var table in AppendOnlyTables)
        {
            sql.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
                $"CREATE TRIGGER {table}_append_only BEFORE UPDATE OR DELETE ON {table} FOR EACH ROW EXECUTE FUNCTION accounting_reject_change();");
            sql.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
                $"CREATE TRIGGER {table}_no_truncate BEFORE TRUNCATE ON {table} FOR EACH STATEMENT EXECUTE FUNCTION accounting_reject_change();");
        }

        sql.AppendLine("CREATE CONSTRAINT TRIGGER journal_entries_balanced AFTER INSERT ON journal_entries DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION accounting_check_entry_balanced();");
        sql.AppendLine("CREATE CONSTRAINT TRIGGER journal_lines_balanced AFTER INSERT ON journal_lines DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION accounting_check_entry_balanced();");
        return sql.ToString();
    }

    public static string DropTriggers()
    {
        var sql = new System.Text.StringBuilder();
        sql.AppendLine("DROP TRIGGER IF EXISTS journal_lines_balanced ON journal_lines;");
        sql.AppendLine("DROP TRIGGER IF EXISTS journal_entries_balanced ON journal_entries;");
        foreach (var table in AppendOnlyTables)
        {
            sql.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"DROP TRIGGER IF EXISTS {table}_no_truncate ON {table};");
            sql.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"DROP TRIGGER IF EXISTS {table}_append_only ON {table};");
        }

        return sql.ToString();
    }
}
