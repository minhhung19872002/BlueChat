import { ApiOutlined, AppstoreAddOutlined, ArrowLeftOutlined, BarChartOutlined, ScheduleOutlined, GlobalOutlined, LinkOutlined, SendOutlined } from "@ant-design/icons";
import { Typography } from "antd";
import { useEffect, useState, type ReactNode } from "react";
import { organisationTiles, type OrganisationTile } from "../../api/organisationTiles";
import { useTranslation } from "react-i18next";
import { useSession } from "../../store/session";
import { BUILT_IN_APPS, type BuiltInApp } from "./appAccess";
import { MyAppSubmissions } from "./MyAppSubmissions";

/** Lower case without accents, so "dien" finds "Điện". */
const fold = (text: string) => text.normalize("NFD").replace(/\p{M}/gu, "").replace(/đ/g, "d").replace(/Đ/g, "D").toLowerCase();

/** One empty list: a selector returning a new [] each time would re-render without end once the session is gone. */
const NONE: string[] = [];

const ICONS: Record<BuiltInApp, ReactNode> = {
  incomingWebhook: <ApiOutlined />, outgoingWebhook: <SendOutlined />, website: <GlobalOutlined />, polls: <BarChartOutlined />, workflows: <ScheduleOutlined />,
};

/**
 * Apps: the apps BlueChat comes with, what each does and where to find it, and whether the organisation's app permission
 * policy blocks it for this person (T-237, docs/00 D73); and, when the app setup policy allows it, the custom apps they send for
 * approval (T-214).
 */
export default function AppsPage() {
  const { t } = useTranslation();
  const blocked = useSession((s) => s.me?.blockedApps ?? NONE);
  const upload = useSession((s) => s.me?.appSetup?.uploadCustomApps ?? false);
  const [selected, setSelected] = useState<BuiltInApp | "custom">(BUILT_IN_APPS[0]);
  // On a phone the list and the chosen app take turns (BUG-143); wider, both show.
  const [open, setOpen] = useState(false);
  const choose = (app: BuiltInApp | "custom") => { setSelected(app); setOpen(true); };
  const isBlocked = (app: BuiltInApp) => blocked.includes(app);
  // The organisation's own tiles from BlueAdmin (P-CHAT-15): links that open in a new tab; nothing shows while loading or on failure.
  const [tiles, setTiles] = useState<OrganisationTile[]>([]);
  // "Browse your apps in a new list view designed to make finding and launching apps easier" (T-816): a filter by name and description.
  const [query, setQuery] = useState("");
  const matches = (...texts: (string | null | undefined)[]) => {
    const wanted = fold(query.trim());
    return wanted.length === 0 || texts.some((text) => text && fold(text).includes(wanted));
  };
  const apps = BUILT_IN_APPS.filter((app) => matches(t(`apps.app.${app}.name`), t(`apps.app.${app}.body`)));
  const shownTiles = tiles.filter((tile) => matches(tile.name, tile.description));
  useEffect(() => {
    let live = true;
    organisationTiles().then((items) => { if (live) setTiles(items); }, () => undefined);
    return () => { live = false; };
  }, []);
  return (
    <div className={`bc-module bc-apps-page${open ? " bc-apps-detail-open" : ""}`}>
      <section className="bc-list" aria-label={t("shell.list", { app: t("nav.apps") })}>
        <Typography.Title level={1} className="bc-list-title">{t("nav.apps")}</Typography.Title>
        <input type="search" className="bc-apps-search" aria-label={t("apps.search")} placeholder={t("apps.search")} value={query}
          onChange={(event) => setQuery(event.target.value)} />
        {apps.length === 0 && shownTiles.length === 0 && <p className="bc-teams-status" role="status">{t("apps.noneFound")}</p>}
        <ul className="bc-apps-list" aria-label={t("apps.builtIn")}>
          {apps.map((app) => <li key={app}>
            <button type="button" className="bc-apps-item" aria-current={selected === app ? "true" : undefined} onClick={() => choose(app)}>
              <span className="bc-apps-icon" aria-hidden="true">{ICONS[app]}</span>
              <span className="bc-apps-name">{t(`apps.app.${app}.name`)}</span>
              {isBlocked(app) && <span className="bc-apps-blocked">{t("apps.blocked")}</span>}
            </button>
          </li>)}
        </ul>
        {shownTiles.length > 0 && <>
          <h2 className="bc-apps-heading">{t("apps.organisation")}</h2>
          <ul className="bc-apps-list" aria-label={t("apps.organisation")}>
            {shownTiles.map((tile) => <li key={tile.id}>
              <a className="bc-apps-item" href={tile.url} target="_blank" rel="noopener noreferrer" referrerPolicy="no-referrer"
                title={tile.description ?? undefined} aria-label={t("apps.openTile", { name: tile.name })}>
                <span className="bc-apps-icon" aria-hidden="true">{tile.iconUrl
                  ? <img src={tile.iconUrl} alt="" referrerPolicy="no-referrer" className="bc-apps-tile-icon" /> : <LinkOutlined />}</span>
                <span className="bc-apps-name">{tile.name}</span>
              </a>
            </li>)}
          </ul>
        </>}
        {upload && <ul className="bc-apps-list" aria-label={t("apps.custom.title")}>
          <li><button type="button" className="bc-apps-item" aria-current={selected === "custom" ? "true" : undefined} onClick={() => choose("custom")}>
            <span className="bc-apps-icon" aria-hidden="true"><AppstoreAddOutlined /></span>
            <span className="bc-apps-name">{t("apps.custom.title")}</span>
          </button></li>
        </ul>}
      </section>
      <section className="bc-content" aria-label={t("shell.content")}>
        <button type="button" className="bc-apps-back" aria-label={t("apps.back")} onClick={() => setOpen(false)}><ArrowLeftOutlined aria-hidden="true" /></button>
        {selected === "custom" ? <MyAppSubmissions /> : <article className="bc-apps-detail">
          <span className="bc-apps-icon bc-apps-icon-large" aria-hidden="true">{ICONS[selected]}</span>
          <Typography.Title level={2}>{t(`apps.app.${selected}.name`)}</Typography.Title>
          <Typography.Paragraph>{t(`apps.app.${selected}.body`)}</Typography.Paragraph>
          <Typography.Paragraph type="secondary">{t(`apps.app.${selected}.where`)}</Typography.Paragraph>
          {isBlocked(selected) && <Typography.Paragraph role="status" type="warning">{t("apps.blockedBody")}</Typography.Paragraph>}
        </article>}
      </section>
    </div>
  );
}
