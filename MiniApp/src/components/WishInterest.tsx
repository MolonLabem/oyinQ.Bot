import { Fragment } from "react";
import type { WishInterestData, WishInterestPerson } from "../api/types";
import { ContactLink } from "./Ui";

function visiblePeople(interest?: WishInterestData): readonly WishInterestPerson[] | undefined {
  return interest?.interestedPeople ?? interest?.interestedNames?.map(name => ({ name }));
}

export function WishInterestPreview({ interest, total }: { interest: WishInterestData; total: number }) {
  const people = visiblePeople(interest);
  if (!people || !total) return null;
  const preview = people.slice(0, 3);
  const more = people.length - preview.length;
  const anonymous = total - people.length;
  return <span className="wish-interest-preview">
    {preview.map((person, index) => <Fragment key={`${index}:${person.name}`}>{index > 0 && ", "}<ContactLink url={person.contactUrl ?? undefined}>{person.name}</ContactLink></Fragment>)}
    {more > 0 && ` · ещё ${more}`}
    {anonymous > 0 && `${preview.length > 0 ? " · " : ""}Анонимно: ${anonymous}`}
  </span>;
}

export function WishInterestList({ interest }: { interest?: WishInterestData }) {
  const people = visiblePeople(interest);
  if (!people?.length) return null;
  return <section className="wish-interest-list">
    <h3>Кто хочет сыграть · {people.length}</h3>
    <ul>{people.map((person, index) => <li key={`${index}:${person.name}`}><ContactLink url={person.contactUrl ?? undefined}>{person.name}</ContactLink></li>)}</ul>
  </section>;
}
