import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { webinarsApi, type EventTemplate } from "../../api/webinars";

/** "Your saved templates" (T-862; town halls: T-920): one fills in all but the date and time, or is deleted from here. */
export function SavedTemplates({ townHall = false, value, onChoose }: { townHall?: boolean; value: string; onChoose: (template: EventTemplate | null) => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const templates = useQuery({ queryKey: ["event-templates"], queryFn: webinarsApi.templates, staleTime: 60_000 });
  const mine = (templates.data ?? []).filter((item) => townHall === (item.settings === null));
  if (mine.length === 0) return null;
  const remove = () => void webinarsApi.removeTemplate(value).then(() => { onChoose(null); return queryClient.invalidateQueries({ queryKey: ["event-templates"] }); })
    .catch(() => undefined);
  return <div className="bc-webinar-templates">
    <label>{t("webinar.savedTemplates")}<select value={value} onChange={(e) => onChoose(mine.find((item) => item.id === e.target.value) ?? null)}>
      <option value="">{t("webinar.noTemplate")}</option>
      {mine.map((item) => <option key={item.id} value={item.id} title={item.description ?? undefined}>{item.name}</option>)}
    </select></label>
    {value && <button type="button" onClick={remove}>{t("webinar.deleteTemplate")}</button>}
  </div>;
}

/** A template's or a copied event's details as the plain text the form edits. */
export const templateDetails = (template: Pick<EventTemplate, "descriptionHtml"> | undefined) =>
  template?.descriptionHtml ? new DOMParser().parseFromString(template.descriptionHtml, "text/html").body.textContent?.trim() ?? "" : "";
