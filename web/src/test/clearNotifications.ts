import { act } from "@testing-library/react";
import { notification } from "antd";

/**
 * Takes down antd's notifications, which cleanup() does not reach: they are drawn in a React tree of their own, and each closes itself after
 * 4.5 seconds, by a timer that outlived the test page ("window is not defined", with every test passed).
 */
export const clearNotifications = () => act(async () => { notification.destroy(); });
