import { useTranslation } from "react-i18next";

/**
 * Trust badge (T-329; Microsoft Support "What's new in Microsoft Teams", February 2026, read 2026-12-13: "Trust Indicators" — badges next
 * to external people show their relationship to the organisation). BlueChat's two relationships: a guest account in the organisation, and
 * someone from another organisation through external access.
 */
export type TrustKind = "guest" | "external";

export function trustOf(person: { isGuest?: boolean; external?: boolean }): TrustKind | undefined {
  return person.external ? "external" : person.isGuest ? "guest" : undefined;
}

export function TrustBadge({ kind }: { kind: TrustKind }) {
  const { t } = useTranslation();
  return <small className={`bc-trust-badge is-${kind}`} title={t(`trust.${kind}Hint`)}>{t(`trust.${kind}`)}</small>;
}
