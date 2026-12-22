"use client";

import { useState, type ComponentType, type SVGProps } from "react";
import { themeCookieValue, themes, type Theme } from "@/lib/theme";
import { MoonIcon, SunIcon, SystemIcon } from "./icons";

const labels: Record<Theme, string> = { system: "System", light: "Light", dark: "Dark" };
const icons: Record<Theme, ComponentType<SVGProps<SVGSVGElement>>> = { system: SystemIcon, light: SunIcon, dark: MoonIcon };

function apply(theme: Theme) {
  document.cookie = themeCookieValue(theme);
  if (theme === "system") document.documentElement.removeAttribute("data-theme");
  else document.documentElement.dataset.theme = theme;
}

/** System, Light or Dark: three radios drawn as one control. The choice is a cookie, so the next page starts in it. */
export function ThemeSwitch({ initial }: { initial: Theme }) {
  const [theme, setTheme] = useState(initial);
  return (
    <fieldset className="flex h-11 shrink-0 items-center gap-0.5 rounded-full border border-rule bg-card p-1">
      <legend className="sr-only">Theme</legend>
      {themes.map((value) => {
        const Icon = icons[value];
        return (
          <label
            key={value}
            title={labels[value]}
            className="grid size-9 cursor-pointer place-items-center rounded-full text-fg-2 transition-colors duration-150 hover:bg-raised has-checked:bg-raised has-checked:text-fg has-focus-visible:outline-2 has-focus-visible:outline-offset-1 has-focus-visible:outline-fg"
          >
            <input
              type="radio"
              name="theme"
              value={value}
              checked={theme === value}
              onChange={() => {
                setTheme(value);
                apply(value);
              }}
              className="sr-only"
            />
            <Icon className="size-[1.15rem]" />
            <span className="sr-only">{labels[value]}</span>
          </label>
        );
      })}
    </fieldset>
  );
}
