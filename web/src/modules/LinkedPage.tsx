import { Fragment, useRef, type ReactNode } from "react";
import { useLocation } from "react-router-dom";

/** A page that reads its link when it opens (useLinkParams) opens anew for each link followed while it is already on screen: a notification, a
 * reminder or a forwarded message's original pressed in Chat led nowhere (BUG-369). The same page without a link, from the app bar, stays as it is. */
export function LinkedPage({ children }: { children: ReactNode }) {
  const location = useLocation();
  const followed = useRef("");
  if (location.search) followed.current = location.key;
  return <Fragment key={followed.current}>{children}</Fragment>;
}
