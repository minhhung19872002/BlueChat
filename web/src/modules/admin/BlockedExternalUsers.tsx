import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { policiesApi, type BlockedExternalUsers as Blocked } from "../../api/policies";

const MAX = 200;

/**
 * People of other organisations nobody here can chat with (T-899; Teams admin center > Users > External access: "Block specific users from
 * communicating with people in my organization", off by default, at most 200).
 */
export function BlockedExternalUsers({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const blocked = useQuery({ queryKey: ["admin-blocked-external-users"], queryFn: policiesApi.blockedExternalUsers });
  const [address, setAddress] = useState("");
  const [error, setError] = useState<string | null>(null);
  if (!blocked.data) return null;
  const { enabled, addresses } = blocked.data;
  const save = (value: Blocked) => {
    setError(null);
    return policiesApi.setBlockedExternalUsers(value).then((saved) => { queryClient.setQueryData(["admin-blocked-external-users"], saved); return true; },
      (e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); return false; });
  };
  return <section aria-label={t("admin.policies.blockedExternal.title")}>
    <h3>{t("admin.policies.blockedExternal.title")}</h3>
    <label><input type="checkbox" checked={enabled} disabled={!canEdit} onChange={(event) => void save({ enabled: event.target.checked, addresses })} />
      {" "}{t("admin.policies.blockedExternal.enable")}</label>
    <p>{t("admin.policies.blockedExternal.help")}</p>
    {enabled && <>
      {canEdit && <form className="bc-admin-filters" onSubmit={(event) => {
        event.preventDefault();
        void save({ enabled, addresses: [...addresses, address.trim()] }).then((saved) => { if (saved) setAddress(""); });
      }}>
        <label>{t("admin.policies.blockedExternal.address")}<input type="email" value={address} maxLength={320} onChange={(event) => setAddress(event.target.value)} /></label>
        <button type="submit" disabled={!address.trim() || addresses.length >= MAX}>{t("admin.policies.blockedExternal.add")}</button>
      </form>}
      <ul className="bc-admin-list">{addresses.map((item) => <li key={item}>{item}
        {canEdit && <button type="button" aria-label={t("admin.policies.blockedExternal.removeNamed", { address: item })}
          onClick={() => void save({ enabled, addresses: addresses.filter((other) => other !== item) })}>{t("admin.policies.blockedExternal.remove")}</button>}</li>)}</ul>
    </>}
    {error && <p role="alert">{error}</p>}
  </section>;
}
