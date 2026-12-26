import { useLayoutEffect, type RefObject } from "react";
import { useLocation } from "react-router-dom";

/** Every screen opens at its top: the element that scrolls stays when the screen in it changes, and kept the old one's place. */
export function useFreshScroll(scroller: RefObject<HTMLElement | null>) {
  const { pathname, hash } = useLocation();
  useLayoutEffect(() => {
    // A link to a part of a page ("/settings#quick-reactions") goes to that part.
    if (scroller.current && !hash) scroller.current.scrollTop = 0;
    // eslint-disable-next-line react-hooks/exhaustive-deps -- only another screen starts again; the hash is read then
  }, [pathname]);
}
