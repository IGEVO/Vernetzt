import type { SocialPostStatus } from '@/types/api'

export const MAX_CAPTION_LENGTH = 2200

export const socialPostStatus: Record<SocialPostStatus, { label: string; color: string; icon: string }> = {
  0: { label: 'Entwurf', color: 'info', icon: 'mdi-pencil-outline' },
  1: { label: 'Freigegeben', color: 'success', icon: 'mdi-check-circle-outline' },
  2: { label: 'Veröffentlicht', color: 'primary', icon: 'mdi-send-check-outline' },
  3: { label: 'Verworfen', color: 'default', icon: 'mdi-close-circle-outline' }
}

/** Address of a rendered image; the version makes the browser load it again after a change. */
export const socialPostImage = (id: string, index: number, version: string): string =>
  `/api/social-media/posts/${id}/images/${index}?v=${version}`

/** "14, 3" to [14, 3]; null if anything else than days between 0 and 90 was entered. */
export function parseLeadDays(value: string): number[] | null {
  const parts = value.split(/[,;\s]+/).filter(Boolean)
  if (parts.length > 5 || parts.some((part) => !/^\d{1,2}$/.test(part) || Number(part) > 90)) return null
  return [...new Set(parts.map(Number))]
}
