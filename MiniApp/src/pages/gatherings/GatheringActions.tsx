import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import type { GatheringDetail } from "../../api/types";
import { CloseIcon } from "../../components/CloseIcon";
import { Field, Notice } from "../../components/Ui";
import { useMobileDialog } from "../../hooks/useMobileDialog";

type Props = {
  value: GatheringDetail;
  busy: boolean;
  error?: string;
  edit: () => void;
  copy?: () => void;
  refresh: () => void;
  change: (path: "close" | "reopen" | "cancel", reason?: string) => Promise<boolean>;
  recruit: () => Promise<string | undefined>;
};

export function GatheringActions({ value, busy, error, edit, copy, refresh, change, recruit }: Props) {
  const [panel, setPanel] = useState<"actions" | "cancel" | null>(null);
  const [reason, setReason] = useState("");
  const [recruitmentResult, setRecruitmentResult] = useState<string>();
  const close = () => setPanel(null);
  const canManage = value.canEdit || value.canClose || value.canReopen || value.canCancel || value.canRequestRecruitment;
  const cancelling = panel === "cancel" && value.canCancel;
  if (!canManage) return copy ? <button className="gathering-tools-trigger" disabled={busy} onClick={copy}>Повторить сбор</button> : null;

  return <>
    <button type="button" className="gathering-tools-trigger" aria-label="Действия со сбором" aria-haspopup="dialog"
      aria-expanded={panel !== null} onClick={() => { setRecruitmentResult(undefined); setPanel("actions"); refresh(); }}>
      Действия <span className="gathering-tools-chevron" aria-hidden="true" />
    </button>
    {panel && <ActionsDialog title={cancelling ? "Отменить сбор?" : "Действия со сбором"} close={close}>
      {cancelling ? <form className="gathering-cancel-form" onSubmit={async event => {
        event.preventDefault();
        if (!busy && await change("cancel", reason.trim() || undefined)) close();
      }}>
        <p>Участники получат уведомление. Возобновить сбор после отмены нельзя.</p>
        <Field label="Причина отмены (необязательно)"><textarea maxLength={500} value={reason} onChange={e => setReason(e.target.value)} /></Field>
        <div className="row"><button type="button" onClick={close}>Оставить сбор</button>
          <button className="danger" disabled={busy}>{busy ? "Отменяем…" : "Подтвердить отмену"}</button></div>
      </form> : <div className="gathering-action-list">
        {value.canEdit && <button disabled={busy} onClick={() => { close(); edit(); }}>Изменить сбор</button>}
        {(value.canClose || value.canReopen) && <button disabled={busy} onClick={async () => {
          if (await change(value.canClose ? "close" : "reopen")) close();
        }}>{value.canClose ? "Закрыть запись" : "Открыть запись"}</button>}
        {value.canRequestRecruitment && <button disabled={busy} onClick={async () => setRecruitmentResult(await recruit())}>
          Отправить дайджест<small>В чат придёт список ближайших сборов, где нужны игроки.</small>
        </button>}
        {(recruitmentResult || value.recruitmentDelivery) && <p className="gathering-action-status" role="status">{recruitmentResult || value.recruitmentDelivery}</p>}
        {copy && <button disabled={busy} onClick={() => { close(); copy(); }}>Повторить сбор</button>}
        {value.canCancel && <button className="gathering-action-cancel" disabled={busy} onClick={() => { setReason(""); setPanel("cancel"); }}>Отменить сбор</button>}
      </div>}
      {error && <Notice kind="danger">{error}</Notice>}
    </ActionsDialog>}
  </>;
}

function ActionsDialog({ title, close, children }: { title: string; close: () => void; children: ReactNode }) {
  const ref = useMobileDialog(close);
  const titleId = useId();
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => { heading.current?.focus({ preventScroll: true }); }, [title]);
  return <dialog className="catalog-dialog gathering-actions-dialog" ref={ref} aria-labelledby={titleId}
    onCancel={e => { e.preventDefault(); close(); }} onClick={e => { if (e.target === ref.current) close(); }}>
    <div className="catalog-dialog-layout">
      <header><h2 ref={heading} id={titleId} tabIndex={-1}>{title}</h2>
        <button type="button" className="catalog-filter-close" aria-label="Закрыть" onClick={close}><CloseIcon /></button></header>
      <div className="catalog-dialog-scroll">{children}</div>
    </div>
  </dialog>;
}
