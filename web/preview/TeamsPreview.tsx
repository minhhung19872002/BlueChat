import { useState } from "react";
import { TeamsWorkspace, type ChannelSelection, type TeamSummary } from "../src/modules/teams/TeamsWorkspace";

const teams: TeamSummary[] = [
  { id: "project", name: "Dự án mẫu", channels: [{ id: "general", name: "Chung" }, { id: "ideas", name: "Ý tưởng" }] },
  { id: "community", name: "Cộng đồng mẫu", channels: [{ id: "news", name: "Thông báo" }] },
];

export function TeamsPreview() {
  const [selected, setSelected] = useState<ChannelSelection | null>(null);
  return <TeamsWorkspace teams={teams} selected={selected} onSelect={setSelected} />;
}
