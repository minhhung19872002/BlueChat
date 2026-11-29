import { useState } from "react";
import { ActivityWorkspace, type ActivityItem } from "../src/modules/activity/ActivityWorkspace";

const sample: ActivityItem[] = [
  { id: "mention", kind: "mention", title: "Lượt nhắc mẫu", description: "Bạn được nhắc trong một cuộc trò chuyện mẫu.", occurredAt: new Date().toISOString(), read: false },
  { id: "meeting", kind: "meeting", title: "Lời mời họp mẫu", description: "Một cuộc họp mẫu đã được thêm vào lịch.", occurredAt: new Date(Date.now() - 3_600_000).toISOString(), read: true },
];

export function ActivityPreview() {
  const [items, setItems] = useState(sample);
  const [selected, setSelected] = useState<string | null>(null);
  return <ActivityWorkspace items={items} selectedId={selected} onSelect={setSelected} onMarkRead={(id) => setItems((current) => current.map((item) => item.id === id ? { ...item, read: true } : item))} onMarkAllRead={() => setItems((current) => current.map((item) => ({ ...item, read: true })))} />;
}
