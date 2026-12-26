import { act } from "@testing-library/react";
import { notification } from "antd";

const turn = globalThis.setImmediate; // the real one, also where a test has fake timers

/**
 * Takes down antd's notifications, which cleanup() does not reach: they are drawn in a React tree of their own, made a moment after the first
 * one is asked for, and each closes itself after 4.5 seconds. Its timer, or a render still queued, outlived the test page ("window is not
 * defined", with every test passed). So: ask, let what is queued run, twice.
 */
export async function clearNotifications(): Promise<void> {
  for (let round = 0; round < 2; round++) {
    await act(async () => { notification.destroy(); });
    for (let i = 0; i < 5; i++) await act(() => new Promise<void>((resolve) => turn(() => resolve())));
  }
}
