import { Alert, Button, Result, Spin, Typography } from "antd";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { completeSignIn, signIn } from "../auth/auth";
import i18n from "../i18n";
import { Logo } from "../layout/Logo";

/** Full-page notice when config.json names no BlueID: sign-in is unavailable, no bypass (spec §2.1). */
export function NotConfiguredPage() {
  const { t } = useTranslation();
  return (
    <main className="bc-center" id="bc-main">
      <Logo />
      <Result
        status="warning"
        title={<h1 className="bc-result-title">{t("notConfigured.title")}</h1>}
        subTitle={t("notConfigured.body")}
        extra={<Typography.Text type="secondary">{t("notConfigured.hint")}</Typography.Text>}
      />
    </main>
  );
}

export function SignInPage({ sessionEnded = false }: { sessionEnded?: boolean }) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  return (
    <main className="bc-center" id="bc-main">
      <Logo />
      <Typography.Title level={1}>{t("signIn.title")}</Typography.Title>
      <Typography.Paragraph className="bc-center-text">{t("signIn.body")}</Typography.Paragraph>
      {sessionEnded && <Alert type="info" showIcon message={t("signIn.sessionEnded")} />}
      <Button
        type="primary"
        size="large"
        loading={busy}
        onClick={() => {
          setBusy(true);
          void signIn(i18n.language).catch(() => setBusy(false));
        }}
      >
        {busy ? t("signIn.redirecting") : t("signIn.button")}
      </Button>
    </main>
  );
}

export function AuthCallbackPage({ onSignedIn }: { onSignedIn: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let cancelled = false;
    completeSignIn()
      .then((to) => {
        if (cancelled) return;
        onSignedIn();
        navigate(to, { replace: true });
      })
      .catch(() => !cancelled && setFailed(true));
    return () => {
      cancelled = true;
    };
  }, [navigate, onSignedIn]);
  if (failed) {
    return (
      <main className="bc-center" id="bc-main">
        <Result
          status="error"
          title={<h1 className="bc-result-title">{t("callback.failed")}</h1>}
          extra={
            <Button type="primary" onClick={() => void signIn(i18n.language)}>
              {t("callback.retry")}
            </Button>
          }
        />
      </main>
    );
  }
  return <Loading label={t("callback.working")} />;
}

export function Loading({ label }: { label?: string }) {
  const { t } = useTranslation();
  return (
    <main className="bc-center" id="bc-main" aria-busy="true">
      <Spin size="large" />
      <Typography.Text>{label ?? t("app.loading")}</Typography.Text>
    </main>
  );
}

export function ErrorPage({ message, onRetry }: { message: string; onRetry?: () => void }) {
  const { t } = useTranslation();
  return (
    <main className="bc-center" id="bc-main">
      <Result
        status="error"
        title={<h1 className="bc-result-title">{message}</h1>}
        extra={onRetry && <Button onClick={onRetry}>{t("error.retry")}</Button>}
      />
    </main>
  );
}
