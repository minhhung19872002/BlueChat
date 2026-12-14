import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { customRolesApi, type CustomRole } from "../../api/customRoles";
import { PersonSearch } from "./PoliciesAdmin";

/**
 * Custom admin roles (T-527; Microsoft Tech Community "What's new in Microsoft Teams | October - December 2026", read 2026-12-14:
 * "IT admins can create custom roles with granular permissions for managing Teams policies"). A role is made from chosen permissions —
 * only those the one making it holds, never managing roles — and given to people of the organisation; changes are audited.
 */
/** i18next reads dots as nesting, so a permission's label key spells them as underscores. */
const permissionKey = (permission: string) => `admin.roles.permissions.${permission.replace(/\./g, "_")}`;

export function CustomRolesAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: ["admin", "custom-roles"], queryFn: customRolesApi.list });
  const [editing, setEditing] = useState<CustomRole | "new" | null>(null);
  const refresh = () => queryClient.invalidateQueries({ queryKey: ["admin", "custom-roles"] });
  const change = useMutation({ mutationFn: (run: () => Promise<unknown>) => run(), onSuccess: refresh });
  const failure = list.error ?? change.error;
  return <section className="bc-admin-section" aria-label={t("admin.roles.title")}>
    <h2>{t("admin.roles.title")}</h2>
    <p>{t("admin.roles.intro")}</p>
    {canEdit && editing === null && <button type="button" onClick={() => setEditing("new")}>{t("admin.roles.new")}</button>}
    {editing !== null && list.data && <RoleForm role={editing === "new" ? null : editing} grantable={list.data.grantable}
      onCancel={() => setEditing(null)}
      onSave={async (name, description, permissions) => {
        await change.mutateAsync(() => editing === "new" ? customRolesApi.create(name, description, permissions)
          : customRolesApi.update(editing.id, name, description, permissions));
        setEditing(null);
      }} />}
    {list.isLoading ? <p>{t("app.loading")}</p> : (list.data?.roles ?? []).length === 0 ? <p>{t("admin.roles.none")}</p>
      : <ul className="bc-admin-reports">{list.data!.roles.map((role) => <li key={role.id} aria-label={role.name}>
        <p><strong>{role.name}</strong>{role.description && ` · ${role.description}`}</p>
        <p>{role.permissions.map((permission) => t(permissionKey(permission))).join(", ")}</p>
        <p>{t("admin.roles.members")}: {role.members.length === 0 ? t("admin.roles.noMembers") : null}</p>
        <ul>{role.members.map((member) => <li key={member.userId}>{member.displayName}{member.email ? ` (${member.email})` : ""}
          {canEdit && <button type="button" aria-label={t("admin.roles.remove", { name: member.displayName })}
            onClick={() => change.mutate(() => customRolesApi.unassign(role.id, member.userId))}>×</button>}</li>)}</ul>
        {canEdit && <div className="bc-admin-filters">
          <PersonSearch label={t("admin.roles.give")} onPick={(person) => change.mutate(() => customRolesApi.assign(role.id, [person.userId]))} />
          <button type="button" onClick={() => setEditing(role)}>{t("admin.roles.edit")}</button>
          <button type="button" onClick={() => { if (window.confirm(t("admin.roles.confirmDelete", { name: role.name }))) change.mutate(() => customRolesApi.remove(role.id)); }}>
            {t("admin.roles.delete")}</button>
        </div>}
      </li>)}</ul>}
    <p><small>{t("admin.roles.hint")}</small></p>
    {failure && <p role="alert">{failure instanceof ApiError ? failure.title : t("people.failed")}</p>}
  </section>;
}

function RoleForm({ role, grantable, onSave, onCancel }: {
  role: CustomRole | null; grantable: string[];
  onSave: (name: string, description: string, permissions: string[]) => Promise<void>; onCancel: () => void;
}) {
  const { t } = useTranslation();
  const [name, setName] = useState(role?.name ?? "");
  const [description, setDescription] = useState(role?.description ?? "");
  const [chosen, setChosen] = useState<string[]>(role?.permissions ?? []);
  // A permission already in the role but not the editor's own stays listed, so saving does not quietly drop it.
  const shown = [...grantable, ...chosen.filter((permission) => !grantable.includes(permission))];
  const submit = (event: FormEvent) => { event.preventDefault(); void onSave(name.trim(), description, chosen).catch(() => undefined); };
  return <form className="bc-admin-form" aria-label={t(role ? "admin.roles.edit" : "admin.roles.new")} onSubmit={submit}>
    <label>{t("admin.roles.name")}<input value={name} maxLength={64} onChange={(e) => setName(e.target.value)} /></label>
    <label>{t("admin.roles.description")}<input value={description} maxLength={300} onChange={(e) => setDescription(e.target.value)} /></label>
    <fieldset><legend>{t("admin.roles.permissionsLabel")}</legend>
      {shown.map((permission) => <label key={permission} className="bc-team-toggle"><input type="checkbox" checked={chosen.includes(permission)}
        disabled={!grantable.includes(permission)}
        onChange={(e) => setChosen((list) => e.target.checked ? [...list, permission] : list.filter((p) => p !== permission))} />
        {t(permissionKey(permission))}</label>)}
    </fieldset>
    <div className="bc-admin-actions">
      <button type="submit" className="bc-primary" disabled={!name.trim() || chosen.length === 0}>{t("admin.roles.save")}</button>
      <button type="button" onClick={onCancel}>{t("admin.policies.cancel")}</button>
    </div>
  </form>;
}
