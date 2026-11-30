import { LogoutOutlined, SettingOutlined, SafetyOutlined, UserOutlined } from "@ant-design/icons";
import { Avatar, Dropdown, Tooltip, type MenuProps } from "antd";
import { useEffect, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { NavLink, useNavigate } from "react-router-dom";
import { signOut } from "../auth/auth";
import { disconnectGateway } from "../realtime/gateway";
import { useSession } from "../store/session";
import { ActivityBadge } from "./ActivityBadge";
import { Logo } from "./Logo";
import { ShortcutsDialog } from "./ShortcutsDialog";
import { appForShortcut, railApps } from "./apps";

/**
 * Collaboration-app navigation (spec §7.1): app rail on the inline-start side, list pane, content. On narrow screens
 * (PWA phone, 375 px) the rail becomes a bottom bar. Presentation is BlueChat's own.
 */
export function AppShell({ children, preview = false }: { children: ReactNode; preview?: boolean }) {
  const { t } = useTranslation();
  const me = useSession((s) => s.me);
  const navigate = useNavigate();
  const [shortcutsOpen, setShortcutsOpen] = useState(false);
  const isAdmin = me?.permissions.some((p) => p.startsWith("chat.admin.") || p.startsWith("chat.platform.")) ?? false;

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const mod = e.ctrlKey || e.metaKey;
      if (mod && !e.shiftKey && !e.altKey && e.key === ".") {
        e.preventDefault();
        setShortcutsOpen(true);
        return;
      }
      if (mod && !e.shiftKey && !e.altKey && e.key === ",") {
        e.preventDefault();
        navigate("/settings");
        return;
      }
      const app = appForShortcut(e);
      if (app) {
        e.preventDefault();
        navigate(app.path);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [navigate]);

  const menu: MenuProps["items"] = [
    { key: "settings", icon: <SettingOutlined />, label: t("shell.settings"), onClick: () => navigate("/settings") },
    ...(isAdmin ? [{ key: "admin", icon: <SafetyOutlined />, label: t("nav.admin"), onClick: () => navigate("/admin") }] : []),
    { key: "shortcuts", label: t("shell.shortcuts"), onClick: () => setShortcutsOpen(true) },
    { type: "divider" },
    {
      key: "signout",
      icon: <LogoutOutlined />,
      label: t("shell.signOut"),
      onClick: () => {
        void disconnectGateway().then(() => signOut());
      },
    },
  ];

  const userButton = (
    <Dropdown menu={{ items: menu }} trigger={["click"]} placement="topLeft">
      <button type="button" className="bc-user-button" aria-label={t("shell.userMenu", { name: me?.displayName ?? "" })}>
        <Avatar size={32} icon={<UserOutlined />} className="bc-avatar" />
        <span className="bc-user-name">{me?.displayName}</span>
      </button>
    </Dropdown>
  );

  return (
    <div className="bc-shell">
      <a className="bc-skip" href="#bc-main">
        {t("shell.skipToContent")}
      </a>
      <header className="bc-topbar">
        <Logo />
        {!preview && userButton}
      </header>
      <nav className="bc-rail" aria-label={t("nav.label")}>
        <div className="bc-rail-logo">
          <Logo compact />
        </div>
        <ul className="bc-rail-apps">
          {railApps.map((a) => (
            <li key={a.key}>
              <Tooltip title={t(`nav.${a.key}`)} placement="right">
                <NavLink to={a.path} className={({ isActive }) => (isActive ? "bc-rail-link active" : "bc-rail-link")}>
                  <span className="bc-rail-icon" aria-hidden="true">
                    {a.icon}
                  </span>
                  <span className="bc-rail-label">{t(`nav.${a.key}`)}</span>
                  {a.key === "activity" && <ActivityBadge />}
                </NavLink>
              </Tooltip>
            </li>
          ))}
        </ul>
        {!preview && <div className="bc-rail-user">{userButton}</div>}
      </nav>
      <main id="bc-main" className="bc-main" tabIndex={-1}>
        {children}
      </main>
      <ShortcutsDialog open={shortcutsOpen} onClose={() => setShortcutsOpen(false)} />
    </div>
  );
}
