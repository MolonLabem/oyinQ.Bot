import { useState } from "react";
import { ApiError, api } from "../../api/client";
import type { AdminCamp, Bootstrap, Community } from "../../api/types";
import { BackButton, ErrorState, Loading, Notice, Page } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { CampRegistrationForm, type RegistrationState } from "../camp/CampRegistration";
import { CreateGathering } from "../gatherings/GatheringsPage";

export function campFirstGatheringStep(camp: AdminCamp) {
  if (camp.gatherings !== 0 || camp.isBotUnavailable || !["Draft", "Active"].includes(camp.status)) return;
  if (!camp.startsAtUtc || !camp.endsAtUtc) return "dates";
  if (Date.parse(camp.endsAtUtc) <= Date.now()) return camp.status === "Draft" ? "dates" : undefined;
  return camp.status === "Draft" ? "activate" : "registration";
}

export function useFirstCampRegistration(camp: AdminCamp | undefined, visible: boolean, creating = false) {
  const key = visible && camp?.status === "Active" && (creating || campFirstGatheringStep(camp) === "registration") ? camp.communityKey : undefined;
  const request = useAsync(async () => key ? {
    key, registration: await api<RegistrationState>(`/camp/registration?community=${encodeURIComponent(key)}`),
  } : undefined, [key]);
  return {
    state: key && request.data?.key === key ? request.data?.registration : undefined,
    loading: request.loading,
    error: request.error,
    forbidden: request.failure instanceof ApiError && request.failure.status === 403,
    reload: request.reload,
  };
}

export function ClubFirstGathering({ community, bggAvailable, back }: {
  community: Community; bggAvailable: boolean; back: () => void;
}) {
  const access = useAsync(async () => (await api<Bootstrap>("/communities")).communities
    .some(item => item.key === community.key && item.mode === "Club"), [community.key]);
  if (access.data && !access.error && !access.loading) return <CreateGathering community={community} bggAvailable={bggAvailable} onDone={back} editRegistration={back} />;
  return <Page title="Первый сбор" actions={<BackButton onClick={back} />}>
    {access.loading ? <Loading /> : access.error ? <ErrorState message={access.error} retry={access.reload} />
      : <Notice kind="warning">Вступите в Telegram-группу клуба, чтобы создать сбор. <button type="button" onClick={access.reload}>Проверить доступ</button></Notice>}
  </Page>;
}

export function CampFirstGathering({ community, bggAvailable, registration, back }: {
  community: Community; bggAvailable: boolean; registration: ReturnType<typeof useFirstCampRegistration>; back: () => void;
}) {
  const [editing, setEditing] = useState(false);
  const state = registration.state;
  const active = state?.campStatus === "Active" && !state.registrationUnavailableReason && state.startDate && state.endDate;
  if (active && state && !registration.error && !registration.loading) {
    if (editing || !state.registration?.registered || state.canCreateGathering === false) {
      return <CampRegistrationForm community={community} state={state} cancel={back} done={() => {
        setEditing(false);
        void registration.reload();
      }} />;
    }
    return <CreateGathering community={{
      ...community, startDate: state.startDate, endDate: state.endDate, startsAtUtc: state.startsAtUtc, endsAtUtc: state.endsAtUtc,
    }} bggAvailable={bggAvailable} onDone={back} editRegistration={() => setEditing(true)} />;
  }
  return <Page title="Первый сбор" actions={<BackButton onClick={back} />}>
    {registration.loading ? <Loading /> : registration.error ? <ErrorState message={registration.error} retry={registration.reload} />
      : <Notice kind="warning">{state?.registrationUnavailableReason ?? "Регистрация на кэмп сейчас недоступна."}</Notice>}
  </Page>;
}
