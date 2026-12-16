"use client";

import { useState } from "react";
import { parseTaka } from "@/lib/money";
import { Field, Input } from "../ui";

/** An amount typed in taka. Reports minor units (poisha), or null while the text is not a valid amount. */
export function MoneyInput({
  label = "Amount (৳)",
  name,
  onChange,
  hint,
}: {
  label?: string;
  name: string;
  onChange: (minor: number | null) => void;
  hint?: string;
}) {
  const [error, setError] = useState<string>();
  return (
    <Field label={label} hint={hint} error={error}>
      {(props) => (
        <Input
          {...props}
          name={name}
          inputMode="decimal"
          autoComplete="off"
          placeholder="0.00"
          required
          onChange={(event) => {
            const parsed = parseTaka(event.target.value);
            onChange(parsed.ok ? parsed.minor : null);
            if (parsed.ok || event.target.value.trim() === "") setError(undefined);
          }}
          onBlur={(event) => {
            const parsed = parseTaka(event.target.value);
            setError(parsed.ok ? undefined : parsed.error);
          }}
        />
      )}
    </Field>
  );
}
