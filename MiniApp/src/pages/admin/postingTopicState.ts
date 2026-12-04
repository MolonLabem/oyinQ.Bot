import type { PostingTopicSettings } from "../../api/types";

export const shouldShowPostingTopic = (settings?: PostingTopicSettings) => settings?.isForum === true;

export const unknownTopicName = "Название темы не определено";

export const postingTopicTitle = (settings: PostingTopicSettings) =>
  settings.messageThreadId === null ? "Основная тема" : settings.topicName ?? unknownTopicName;

export const selectablePostingTopics = (settings: PostingTopicSettings, allowClosed = false) =>
  settings.knownTopics.filter((topic) => topic.messageThreadId > 1 && (allowClosed || !topic.isClosed));
