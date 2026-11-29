import { useTranslation } from "react-i18next";

// BlueChat's own mark: a speech bubble cut from a rounded square, plus the wordmark. Colours come from tokens.
export function Logo({ compact = false }: { compact?: boolean }) {
  const { t } = useTranslation();
  return (
    <span className="bc-logo" role="img" aria-label={t("app.name")}>
      <svg viewBox="0 0 32 32" width="28" height="28" aria-hidden="true" focusable="false">
        <rect width="32" height="32" rx="8" fill="var(--bc-primary)" />
        <path d="M8 10h11a5 5 0 0 1 0 10h-4l-5 4v-4H8z" fill="var(--bc-onPrimary)" />
      </svg>
      {!compact && <span className="bc-logo-word" aria-hidden="true">{t("app.name")}</span>}
    </span>
  );
}
