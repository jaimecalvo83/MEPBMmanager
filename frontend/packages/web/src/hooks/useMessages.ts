import { useQuery, useMutation, useQueryClient } from 'react-query';
import { messagesApi } from '../api/client';
import type { MessageItem } from '../types';

export interface MessagesPage {
  messages: MessageItem[];
  total: number;
  page: number;
}

const PAGE_SIZE = 50;

export function useMessages(gameId: string, page = 1) {
  return useQuery<MessagesPage>(['messages', gameId, page], async () => {
    const { data } = await messagesApi.list(gameId, page);
    return data as MessagesPage;
  }, { keepPreviousData: true });
}

export function messagesPageCount(total: number): number {
  return Math.max(1, Math.ceil(total / PAGE_SIZE));
}

export function useSendMessage(gameId: string) {
  const queryClient = useQueryClient();
  return useMutation(
    ({ subject, content }: { subject: string; content: string }) =>
      messagesApi.send(gameId, subject, content),
    { onSuccess: () => queryClient.invalidateQueries(['messages', gameId]) }
  );
}

export function useMarkRead(gameId: string) {
  const queryClient = useQueryClient();
  return useMutation(
    (messageId: string) => messagesApi.markRead(gameId, messageId),
    { onSuccess: () => queryClient.invalidateQueries(['messages', gameId]) }
  );
}
