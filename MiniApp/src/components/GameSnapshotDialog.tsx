import type { ComponentProps, ReactNode } from "react";
import { useMobileDialog } from "../hooks/useMobileDialog";
import { CloseIcon } from "./CloseIcon";
import { GameDescription, GameOverview } from "./GameOverview";

export function GameSnapshotDialog({ game, close, children }: {
  game: ComponentProps<typeof GameOverview>["game"]; close: () => void; children?: ReactNode;
}) {
  const dialog = useMobileDialog(close);
  return <dialog ref={dialog} className="catalog-dialog game-snapshot-dialog" aria-label={game.name}
    onCancel={event => { event.preventDefault(); close(); }} onClick={event => { if (event.target === dialog.current) close(); }}>
    <div className="catalog-dialog-layout">
      <header><h2>Об игре</h2><button type="button" className="catalog-filter-close" aria-label="Закрыть" onClick={close}><CloseIcon /></button></header>
      <div className="catalog-dialog-scroll"><GameOverview game={game}>{children}</GameOverview><GameDescription game={game} /></div>
    </div>
  </dialog>;
}
