import { Tabs } from "../../components/Ui";
import type { GatheringListView } from "./gatheringListState";

export type GatheringSection = GatheringListView | "calendar";

export function GatheringTabs({ active, select }: { active: GatheringSection; select: (next: GatheringSection) => void }) {
  return <Tabs className="member-schedule-tabs" label="Раздел сборов" active={active}
    items={[{ id: "upcoming", label: "Предстоящие" }, { id: "calendar", label: "Календарь" }, { id: "history", label: "История" }]}
    onChange={id => select(id as GatheringSection)} />;
}
