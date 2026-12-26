import { act } from "@testing-library/react";
import { notification, unstableSetRender } from "antd";
import { createRoot, type Root } from "react-dom/client";
import { afterAll } from "vitest";

// antd draws its notifications in a React root of its own that nothing ever takes down. A render still queued there ran after the test page was
// gone ("window is not defined", with every test passed). Here the root is made by us, so it can be unmounted with the file's last test.
const roots = new Map<Element | DocumentFragment, Root>();
unstableSetRender((node, container) => {
  const root = roots.get(container) ?? createRoot(container);
  roots.set(container, root);
  root.render(node);
  return async () => { root.unmount(); roots.delete(container); };
});
// A place of their own on the page: a test that empties the page takes the place away, not what React keeps in it.
let place: HTMLElement | undefined;
notification.config({ getContainer: () => {
  if (!place?.isConnected) place = document.body.appendChild(document.createElement("div"));
  return place;
} });
afterAll(async () => {
  await act(async () => { for (const root of roots.values()) root.unmount(); });
  roots.clear();
});

/** Takes down the notifications a test left open; cleanup() does not reach them. */
export const clearNotifications = () => act(async () => { notification.destroy(); });
