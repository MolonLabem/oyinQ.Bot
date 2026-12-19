export {};
declare global {
  interface TelegramBackButton { show(): void; hide(): void; onClick(callback: () => void): void; offClick(callback: () => void): void }
  interface TelegramMainButton { show(): void; hide(): void; enable(): void; disable(): void; onClick(callback: () => void): void; offClick(callback: () => void): void; setText(text: string): void }
  interface TelegramHaptic { notificationOccurred(type: "error" | "success" | "warning"): void; impactOccurred(style: "light" | "medium" | "heavy"): void }
  interface TelegramWebApp {
    initData: string; initDataUnsafe: { start_param?: string }; colorScheme: "light" | "dark";
    themeParams?: { bg_color?: string };
    ready(): void; expand(): void; requestFullscreen?(): void; exitFullscreen?(): void;
    openLink?(url: string): void;
    isFullscreen?: boolean; isExpanded?: boolean; isActive?: boolean; viewportStableHeight?: number;
    onEvent(event: string, callback: (payload?: unknown) => void): void; offEvent(event: string, callback: (payload?: unknown) => void): void;
    requestChat(preparedButtonId: string, callback?: (sent: boolean) => void): void;
    BackButton: TelegramBackButton; MainButton: TelegramMainButton; HapticFeedback?: TelegramHaptic;
    showConfirm?(message: string, callback: (confirmed: boolean) => void): void;
    enableClosingConfirmation?(): void;
    disableClosingConfirmation?(): void;
    openTelegramLink?(url: string): void;
  }
  interface Window { Telegram?: { WebApp: TelegramWebApp } }
}
