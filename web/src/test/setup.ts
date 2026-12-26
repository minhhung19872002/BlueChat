import { configure } from "@testing-library/react";
import { afterAll } from "vitest";

// How long findBy… and waitFor keep looking: the default second is too short when the machine is busy with other work.
configure({ asyncUtilTimeout: 8000 });

// antd draws its notifications in a React tree of its own, which cleanup() does not take down: a render still queued there ran after the
// page was gone ("window is not defined", with every test passed). What is queued runs now; an error in it still fails the run.
const turn = globalThis.setImmediate;
afterAll(async () => { for (let i = 0; i < 5; i++) await new Promise<void>((resolve) => turn(() => resolve())); });
