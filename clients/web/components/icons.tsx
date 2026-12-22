import type { ReactNode, SVGProps } from "react";

/**
 * The app's icon set: authored on a 24 px grid, one 1.75 stroke, round caps and joins, `currentColor`. Decorative by default (aria-hidden); give a `title` to
 * make one meaningful.
 */
function Icon({ children, title, className = "size-5", ...props }: SVGProps<SVGSVGElement> & { title?: string; children: ReactNode }) {
  return (
    <svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={1.75}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden={title ? undefined : true}
      role={title ? "img" : undefined}
      focusable="false"
      {...props}
    >
      {title && <title>{title}</title>}
      {children}
    </svg>
  );
}

type P = SVGProps<SVGSVGElement> & { title?: string };

/** The network: three stations joined by lines with a 45 degree bend. */
export const MapIcon = (p: P) => (
  <Icon {...p}>
    <circle cx="5" cy="18" r="2" />
    <circle cx="12" cy="11" r="2" />
    <circle cx="19" cy="6" r="2" />
    <path d="M6.4 16.6 10.6 12.4M13.5 9.6 17.4 7" />
    <path d="M12 13v6h7" />
  </Icon>
);

export const IdentityIcon = (p: P) => (
  <Icon {...p}>
    <rect x="3" y="5" width="18" height="14" rx="2" />
    <circle cx="9" cy="11" r="2.25" />
    <path d="M5.5 16.5c.6-1.6 1.9-2.5 3.5-2.5s2.9.9 3.5 2.5M15 10h3M15 13.5h3" />
  </Icon>
);

export const WalletIcon = (p: P) => (
  <Icon {...p}>
    <path d="M4 7.5h14a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a1 1 0 0 1-1-1z" />
    <path d="M4 7.5V6a2 2 0 0 1 2-2h9.5" />
    <path d="M15.5 13.5h4.5" />
    <circle cx="16" cy="13.5" r=".5" fill="currentColor" />
  </Icon>
);

export const InboxIcon = (p: P) => (
  <Icon {...p}>
    <path d="M3 13.5 5.5 5h13l2.5 8.5V19H3z" />
    <path d="M3 13.5h5l1.5 2.5h5l1.5-2.5h5" />
  </Icon>
);

export const OperatorIcon = (p: P) => (
  <Icon {...p}>
    <rect x="5" y="4" width="14" height="17" rx="2" />
    <path d="M9 4V3h6v1" />
    <path d="m8.5 12 2.25 2.25L15.5 9.5M8.5 17.5h7" />
  </Icon>
);

export const ShieldIcon = (p: P) => (
  <Icon {...p}>
    <path d="M12 3 5 5.5V11c0 4.4 2.9 8.1 7 10 4.1-1.9 7-5.6 7-10V5.5z" />
    <circle cx="12" cy="11" r="2" />
    <path d="M12 13v3" />
  </Icon>
);

export const TerminalIcon = (p: P) => (
  <Icon {...p}>
    <rect x="3" y="4.5" width="18" height="15" rx="2" />
    <path d="m7 10 3 2.5L7 15M12.5 15H17" />
  </Icon>
);

export const AlertIcon = (p: P) => (
  <Icon {...p}>
    <path d="M12 3.5 2.5 20h19z" />
    <path d="M12 10v4.5" />
    <circle cx="12" cy="17.25" r=".6" fill="currentColor" />
  </Icon>
);

export const CheckIcon = (p: P) => (
  <Icon {...p}>
    <path d="m5 12.5 4.5 4.5L19 7.5" />
  </Icon>
);

export const CloseIcon = (p: P) => (
  <Icon {...p}>
    <path d="m6 6 12 12M18 6 6 18" />
  </Icon>
);

export const ArrowRightIcon = (p: P) => (
  <Icon {...p}>
    <path d="M4 12h15M13.5 6.5 19 12l-5.5 5.5" />
  </Icon>
);

export const PauseIcon = (p: P) => (
  <Icon {...p}>
    <path d="M9 5.5v13M15 5.5v13" />
  </Icon>
);

export const PlayIcon = (p: P) => (
  <Icon {...p}>
    <path d="M7.5 5v14l11-7z" />
  </Icon>
);

export const ClearIcon = (p: P) => (
  <Icon {...p}>
    <path d="M4.5 7h15M10 4h4M6.5 7l1 13h9l1-13M10.5 11v5M13.5 11v5" />
  </Icon>
);

export const SignOutIcon = (p: P) => (
  <Icon {...p}>
    <path d="M14 4H6a1 1 0 0 0-1 1v14a1 1 0 0 0 1 1h8" />
    <path d="M10.5 12H20M16.5 8.5 20 12l-3.5 3.5" />
  </Icon>
);

export const RefreshIcon = (p: P) => (
  <Icon {...p}>
    <path d="M19.5 12a7.5 7.5 0 1 1-2.2-5.3" />
    <path d="M19.5 4.5v4h-4" />
  </Icon>
);

export const InfoIcon = (p: P) => (
  <Icon {...p}>
    <circle cx="12" cy="12" r="8.5" />
    <path d="M12 11v5.5" />
    <circle cx="12" cy="7.75" r=".6" fill="currentColor" />
  </Icon>
);

export const ChevronDownIcon = (p: P) => (
  <Icon {...p}>
    <path d="m6.5 9.5 5.5 5.5 5.5-5.5" />
  </Icon>
);

export const UploadIcon = (p: P) => (
  <Icon {...p}>
    <path d="M12 15.5V4M7 8.5 12 4l5 4.5M4.5 15v4.5h15V15" />
  </Icon>
);

/** Money in: down into the tray. */
export const TopUpIcon = (p: P) => (
  <Icon {...p}>
    <path d="M12 4v11M7 10.5l5 5 5-5M5 20h14" />
  </Icon>
);

export const SendIcon = (p: P) => (
  <Icon {...p}>
    <path d="M6 18 18 6M9 6h9v9" />
  </Icon>
);

export const ReceiveIcon = (p: P) => (
  <Icon {...p}>
    <path d="M18 6 6 18M15 18H6V9" />
  </Icon>
);

export const BankIcon = (p: P) => (
  <Icon {...p}>
    <path d="M4 9.5 12 5l8 4.5zM6 9.5V17M10 9.5V17M14 9.5V17M18 9.5V17M4 20h16" />
  </Icon>
);

export const LedgerIcon = (p: P) => (
  <Icon {...p}>
    <rect x="5" y="3.5" width="14" height="17" rx="2" />
    <path d="M9 8h6M9 12h6M9 16h3.5" />
  </Icon>
);

export const KeyIcon = (p: P) => (
  <Icon {...p}>
    <circle cx="8" cy="15.5" r="3.5" />
    <path d="M10.5 13 19 4.5M15.5 8l3 3" />
  </Icon>
);

export const SunIcon = (p: P) => (
  <Icon {...p}>
    <circle cx="12" cy="12" r="4" />
    <path d="M12 2.5v2M12 19.5v2M2.5 12h2M19.5 12h2M5.3 5.3l1.4 1.4M17.3 17.3l1.4 1.4M18.7 5.3l-1.4 1.4M6.7 17.3l-1.4 1.4" />
  </Icon>
);

export const MoonIcon = (p: P) => (
  <Icon {...p}>
    <path d="M19.5 14.3A8 8 0 1 1 9.7 4.5a6.5 6.5 0 0 0 9.8 9.8z" />
  </Icon>
);

export const SystemIcon = (p: P) => (
  <Icon {...p}>
    <rect x="3" y="4.5" width="18" height="12" rx="2" />
    <path d="M9 20h6M12 16.5V20" />
  </Icon>
);
