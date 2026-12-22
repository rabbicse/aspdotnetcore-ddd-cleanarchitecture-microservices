import type { ReactNode } from "react";
import { InterchangeMark } from "./brand";

/** The sign-in and account-recovery pages: one narrow column under the mark. */
export function AuthFrame({ title, description, children }: { title: string; description: string; children: ReactNode }) {
  return (
    <div className="mx-auto w-full max-w-md pt-2 sm:pt-8">
      <span className="balance-card grid size-16 place-items-center rounded-card">
        <InterchangeMark className="size-10" />
      </span>
      <h1 className="mt-6 text-balance text-[2rem] font-extrabold leading-tight tracking-tight">{title}</h1>
      <p className="mb-7 mt-2 text-pretty text-[0.95rem] leading-relaxed text-fg-2">{description}</p>
      {children}
    </div>
  );
}
