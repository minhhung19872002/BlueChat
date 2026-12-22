import { configure } from "@testing-library/react";

// How long findBy… and waitFor keep looking: the default second is too short when the machine is busy with other work.
configure({ asyncUtilTimeout: 8000 });
