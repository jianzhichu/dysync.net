import http from '@/store/http';
import type { Response } from '@/types';
import type { CancelToken } from 'axios';
export interface AudioExportRecord {
  id: string;
  videoId: string;
  author?: string;
  outputPath?: string;
  fileName?: string;
  videoTitle: string;
  format: string;
  status: string;
  createdAt: string;
  completedAt?: string;
  fileSize: number;
  error?: string;
}
export const createAudioExport = (videoId: string, format: string, overwrite = false, fileName = '', exportId?: string) =>
  http.request<AudioExportRecord, Response<AudioExportRecord>>('/api/audio-exports', 'post_json', { videoId, format, overwrite, fileName, exportId });
export const audioExportHistory = (videoId: string) =>
  http.request<any, Response<AudioExportRecord[]>>('/api/audio-exports/video/' + encodeURIComponent(videoId), 'get');
export const listAudioExports = (page: number, pageSize: number, filters: Record<string, string> = {}) =>
  http.request<any, Response<{ records: AudioExportRecord[]; total: number }>>('/api/audio-exports', 'get', { page, pageSize, ...filters }, { silent: true } as any);
export const fetchAudioExport = (record: AudioExportRecord, cancelToken?: CancelToken) =>
  http.request<any, Blob>(`/api/audio-exports/${encodeURIComponent(record.id)}/download`, 'get', undefined, { responseType: 'blob', cancelToken });
export async function downloadAudioExport(record: AudioExportRecord) {
  const blob = await fetchAudioExport(record);
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = record.fileName || `${(record.videoTitle || '音频').slice(0, 100).replace(/[<>:"/\\|?*\u0000-\u001f]/g, '_')}.${record.format}`;
  anchor.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
