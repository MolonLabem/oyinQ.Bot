import type { PostingTopicSettings } from "../../api/types";

export const shouldShowPostingTopic = (settings?: PostingTopicSettings) => settings?.isForum === true;

export const postingTopicTitle = (settings: PostingTopicSettings) =>
  settings.messageThreadId === null ? "Основная тема" : settings.topicName ?? `Тема #${settings.messageThreadId}`;

export const selectablePostingTopics = (settings: PostingTopicSettings, allowClosed = false) =>
  settings.knownTopics.filter((topic) => topic.messageThreadId > 1 && (allowClosed || !topic.isClosed));

export const companionPostingTopics = (settings: PostingTopicSettings, mode: "Club" | "Camp") =>
  selectablePostingTopics(settings, mode === "Camp").filter(topic => topic.messageThreadId !== settings.messageThreadId);
