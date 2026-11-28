import { Field } from "../../components/Ui";
import type { ProposalSlot } from "../games/timeProposal";

export function rankVoters(voters: NonNullable<ProposalSlot["voters"]>, preferred: string[]) {
  const candidates = voters.filter(v => !v.isOrganizer);
  return [...candidates.filter(v => preferred.includes(v.id)), ...candidates.filter(v => !preferred.includes(v.id))];
}

export function ProposalRoster({ voters, maximum, preferred, select, disabled }: {
  voters: NonNullable<ProposalSlot["voters"]>; maximum: number; preferred: string[];
  select: (ids: string[]) => void; disabled: boolean;
}) {
  const seats = Math.max(0, maximum - 1);
  const ranked = rankVoters(voters, preferred);
  const seated = ranked.slice(0, seats);
  const waiting = ranked.slice(seats);
  return <fieldset className="form-grid" disabled={disabled}><legend>Состав по голосованию</legend>
    <p>Одно место за вами. Остальные по умолчанию получают те, кто раньше выбрал это время и по-прежнему состоит в клубе.</p>
    {ranked.length >= seats && ranked.length > 0 && <p>Число мест задаёт «Максимум». Для меньшего состава можно снизить «Оптимально», затем «Максимум».</p>}
    {!ranked.length ? <p>Пока никто больше не выбрал это время.</p> : waiting.length ? <>
      {seated.map((voter, index) => <Field key={index} label={`Место ${index + 2}`}>
        <select value={voter.id} onChange={event => select(seated.map((v, i) => i === index ? event.target.value : v.id))}>
          {[voter, ...waiting].map(v => <option key={v.id} value={v.id}>{v.name}</option>)}
        </select></Field>)}
      <p>Лист ожидания: {waiting.map(v => v.name).join(", ")}.</p>
    </> : <p>За столом с вами: {seated.map(v => v.name).join(", ")}.</p>}
  </fieldset>;
}
