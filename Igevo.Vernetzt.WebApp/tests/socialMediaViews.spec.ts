import { beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import type { Component } from 'vue'
import SocialAssetField from '@/components/admin/SocialAssetField.vue'
import SocialPostDialog from '@/components/SocialPostDialog.vue'
import SocialMediaSettingsView from '@/views/admin/SocialMediaSettingsView.vue'
import SocialMediaView from '@/views/SocialMediaView.vue'
import { api, ApiError } from '@/services/api'
import type { SocialPostDto, SocialPostStatus } from '@/types/api'
import { socialSettings } from './e2e/support/data'

const notify = vi.fn()
const guard = vi.hoisted(() => ({ leave: undefined as undefined | (() => boolean | Promise<boolean>) }))

vi.mock('@/services/api', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/services/api')>()),
  api: { get: vi.fn(), post: vi.fn(), postForm: vi.fn(), put: vi.fn(), delete: vi.fn() }
}))
vi.mock('@/stores/ui', () => ({ useUiStore: () => ({ notify }) }))
vi.mock('@/stores/auth', () => ({ useAuthStore: () => ({ isAuthenticated: true, hasRole: () => true }) }))
vi.mock('vue-router', async (importOriginal) => ({
  ...(await importOriginal<typeof import('vue-router')>()),
  onBeforeRouteLeave: (callback: () => boolean | Promise<boolean>) => { guard.leave = callback }
}))

const post = (overrides: Partial<SocialPostDto> = {}): SocialPostDto => ({
  id: 'p1', kind: 1, status: 0, title: 'Monatsübersicht Februar 2027', scheduledAtUtc: '2027-01-29T09:00:00Z', imageCount: 2, needsReview: false,
  version: 'v1', publishedAt: null, caption: 'Text', warnings: [], blockingReasons: [], approvedAt: null, approvedByName: null,
  media: [{ id: 'm1', fileName: 'plakat.jpg', previewUrl: '/m1', selected: true }],
  events: [{ eventId: 'e1', title: 'Fest', location: 'Halle', organizer: 'TSV', date: '07.02.', isHighlight: true, selected: true }],
  ...overrides
})

/** Vuetify is not installed: only default slots are rendered, so the state is driven through the instance. */
function render<State>(component: Component, props: Record<string, unknown> = {}) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const wrapper = mount(component, { props, global: { plugins: [[VueQueryPlugin, { queryClient }]], config: { warnHandler: () => {} } } })
  return { wrapper, state: wrapper.vm as unknown as State }
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.post).mockResolvedValue([])
})

describe('SocialPostDialog', () => {
  type State = {
    form: { caption: string; excluded: string[] }; dirty: boolean; confirmClose: boolean; message?: { text: string; failed?: boolean }
    save(regenerate?: boolean): Promise<boolean>; close(): void; remove(): Promise<void>; copyCaption(): Promise<void>; toggleMedia(id: string, selected: boolean): void
  }
  const open = async (value = post()) => {
    vi.mocked(api.get).mockResolvedValue(value)
    const result = render<State>(SocialPostDialog, { postId: 'p1' })
    await flushPromises()
    return result
  }

  it('saves the changes and asks before dropping them', async () => {
    const { wrapper, state } = await open()
    state.toggleMedia('m1', false)
    state.form.caption = 'Neu'
    state.close()
    expect(state.confirmClose).toBe(true)
    expect(wrapper.emitted('close')).toBeUndefined()

    vi.mocked(api.put).mockResolvedValue(post({ caption: 'Neu', media: [] }))
    expect(await state.save()).toBe(true)
    expect(api.put).toHaveBeenCalledWith('/api/social-media/posts/p1', {
      caption: 'Neu', scheduledAtUtc: '2027-01-29T09:00:00.000Z', excludedMediaIds: ['m1'], items: [{ eventId: 'e1', shortTitle: null, shortLocation: null }]
    })
    expect(state.message).toEqual({ text: 'Beitrag wurde gespeichert.' })
    state.close()
    expect(wrapper.emitted('close')).toHaveLength(1)

    await state.save(true)
    expect(api.put).toHaveBeenLastCalledWith(expect.any(String), expect.objectContaining({ caption: '' }))
  })

  it('keeps unsaved input after an error and reloads otherwise', async () => {
    const { state } = await open()
    vi.mocked(api.put).mockRejectedValue(new ApiError('Inzwischen geändert.', 400))
    state.form.caption = 'Meine Eingabe'
    expect(await state.save()).toBe(false)
    expect(state.message).toEqual({ text: 'Inzwischen geändert.', failed: true })
    expect(state.form.caption).toBe('Meine Eingabe')

    state.form.caption = 'Text'
    vi.mocked(api.get).mockResolvedValue(post({ caption: 'Vom Server' }))
    await state.save()
    expect(state.form.caption).toBe('Vom Server')
  })

  it('deletes a discarded post and stays open on failure', async () => {
    const { wrapper, state } = await open(post({ status: 3 }))
    vi.mocked(api.delete).mockRejectedValueOnce(new Error())
    await state.remove()
    expect(state.message?.failed).toBe(true)
    expect(wrapper.emitted('close')).toBeUndefined()

    await state.remove()
    expect(api.delete).toHaveBeenCalledWith('/api/social-media/posts/p1')
    expect(wrapper.emitted('changed')).toHaveLength(1)
    expect(wrapper.emitted('close')).toHaveLength(1)
  })

  it('copies the text', async () => {
    const { state } = await open()
    const writeText = vi.fn()
    vi.stubGlobal('navigator', { clipboard: { writeText } })
    await state.copyCaption()
    expect(writeText).toHaveBeenCalledWith('Text')
    writeText.mockRejectedValue(new Error())
    await state.copyCaption()
    expect(state.message?.failed).toBe(true)
    vi.unstubAllGlobals()
  })
})

describe('SocialMediaView', () => {
  type State = {
    tab: string; visible: { id: string }[]; kind: string; month: string; eventId: string | null; openId: string | null; createDialog: boolean
    eventItems: { value: string; title: string }[]; openCreate(): void; create(): Promise<void>
  }

  it('sorts the posts into the tabs and creates new ones', async () => {
    const list = ([0, 1, 2, 3] as SocialPostStatus[]).map((status) => post({ id: `p${status}`, status }))
    vi.mocked(api.get).mockImplementation(async (url: string) => url.includes('/events/')
      ? [{ id: 'e1', title: 'Fest', startUtc: '2027-02-07T10:00:00Z', isHighlight: true }] : url.endsWith('/posts') ? list : list[0])
    const { state } = render<State>(SocialMediaView)
    await flushPromises()
    const ids = (tab: string) => { state.tab = tab; return state.visible.map((p) => p.id) }
    expect(ids('open')).toEqual(['p1', 'p0'])
    expect(ids('published')).toEqual(['p2'])
    expect(ids('discarded')).toEqual(['p3'])

    state.openCreate()
    state.month = '2027-02'
    vi.mocked(api.post).mockResolvedValue(list[0])
    await state.create()
    expect(api.post).toHaveBeenCalledWith('/api/social-media/posts', { month: '2027-02-01' })
    expect([state.tab, state.openId, state.createDialog]).toEqual(['open', 'p0', false])

    state.openCreate()
    state.kind = 'event'
    await flushPromises()
    expect(state.eventItems[0]!.title).toContain('Fest ★')
    state.eventId = 'e1'
    vi.mocked(api.post).mockRejectedValue(new ApiError('Der Termin wurde nicht gefunden.', 400))
    await state.create()
    expect(api.post).toHaveBeenLastCalledWith('/api/social-media/posts', { eventId: 'e1' })
    expect(notify).toHaveBeenCalledWith('Der Termin wurde nicht gefunden.', 'error')
    expect(state.createDialog).toBe(true)
  })
})

describe('SocialMediaSettingsView', () => {
  type State = {
    model: ReturnType<typeof socialSettings>['settings']; assets: number[]; leadDays: string; dirty: boolean; leaveDialog: boolean
    eventSummary: string; monthSummary: string; preview: string[]; previewError: string
    save(): Promise<void>; decide(leave: boolean): void; assetChanged(asset: number, uploaded: boolean): void; loadPreview(): Promise<void>
  }
  const open = async () => {
    vi.mocked(api.get).mockResolvedValue(socialSettings())
    const result = render<State>(SocialMediaSettingsView)
    await flushPromises()
    return result
  }

  it('describes the schedule and saves it', async () => {
    const { state } = await open()
    expect(state.eventSummary).toBe('Je Highlight 2 Beiträge: 14 Tage vorher, 3 Tage vorher, jeweils um 10:00 Uhr.')
    state.leadDays = '0, 1'
    expect(state.eventSummary).toContain('1 Tag vorher, am Tag selbst')
    state.leadDays = ''
    expect(state.eventSummary).toContain('keine Entwürfe')
    state.leadDays = 'x'
    expect(state.eventSummary).toBe('')
    await state.save()
    expect(api.put).not.toHaveBeenCalled()

    state.leadDays = '5'
    state.model.monthlyLeadDays = 0
    expect(state.monthSummary).toContain('am Monatsersten')
    state.model.monthlyEnabled = false
    expect(state.monthSummary).toContain('keine Monatsübersichten')
    vi.mocked(api.put).mockRejectedValueOnce(new ApiError('Ungültig.', 400))
    await state.save()
    expect(notify).toHaveBeenLastCalledWith('Ungültig.', 'error')
    expect(state.dirty).toBe(true)
    await state.save()
    expect(api.put).toHaveBeenLastCalledWith('/api/social-media/settings', expect.objectContaining({ eventLeadDays: [5], monthlyEnabled: false }))
    expect(state.dirty).toBe(false)
  })

  it('asks before leaving with unsaved changes', async () => {
    const { wrapper, state } = await open()
    const unload = () => { const event = new Event('beforeunload', { cancelable: true }); window.dispatchEvent(event); return event.defaultPrevented }
    expect(guard.leave!()).toBe(true)
    expect(unload()).toBe(false)

    state.leadDays = '5'
    expect(unload()).toBe(true)
    const stay = guard.leave!()
    expect(state.leaveDialog).toBe(true)
    state.decide(false)
    expect(await stay).toBe(false)
    const leave = guard.leave!()
    state.decide(true)
    expect(await leave).toBe(true)

    wrapper.unmount()
    expect(unload()).toBe(false)
  })

  it('loads the preview and reports errors', async () => {
    const { state } = await open()
    vi.mocked(api.post).mockResolvedValue(['QUJD'])
    await state.loadPreview()
    expect(state.preview).toEqual(['data:image/jpeg;base64,QUJD'])
    vi.mocked(api.post).mockRejectedValue(new ApiError('Der Textbereich ragt über das Bild hinaus.', 400))
    await state.loadPreview()
    expect(state.previewError).toContain('ragt über das Bild hinaus')

    state.assetChanged(1, true)
    expect(state.assets).toEqual([1])
    state.assetChanged(1, false)
    expect(state.assets).toEqual([])
  })
})

describe('SocialAssetField', () => {
  const choose = async (size: number) => {
    const { wrapper } = render(SocialAssetField, { asset: 0, label: 'Hintergrund', fallback: 'Einfarbig', uploaded: true })
    const file = new File(['x'], 'bild.png')
    Object.defineProperty(file, 'size', { value: size })
    const input = wrapper.find('input')
    Object.defineProperty(input.element, 'files', { value: [file] })
    await input.trigger('change')
    await flushPromises()
    return wrapper
  }

  it('uploads and removes the file', async () => {
    const wrapper = await choose(1000)
    expect(api.postForm).toHaveBeenCalledWith('/api/social-media/settings/files/0', expect.any(FormData))
    await wrapper.find('v-btn[color="error"]').trigger('click')
    await flushPromises()
    expect(api.delete).toHaveBeenCalledWith('/api/social-media/settings/files/0')
    expect(wrapper.emitted('changed')).toEqual([[true], [false]])
  })

  it('rejects large files and reports errors', async () => {
    await choose(8 * 1024 * 1024)
    expect(api.postForm).not.toHaveBeenCalled()
    expect(notify).toHaveBeenCalledWith('Die Datei ist zu groß (maximal 7 MB).', 'warning')

    vi.mocked(api.postForm).mockRejectedValue(new ApiError('Die Bilddatei ist beschädigt.', 400))
    const wrapper = await choose(1000)
    expect(notify).toHaveBeenLastCalledWith('Die Bilddatei ist beschädigt.', 'error')
    vi.mocked(api.delete).mockRejectedValue(new Error())
    await wrapper.find('v-btn[color="error"]').trigger('click')
    await flushPromises()
    expect(notify).toHaveBeenLastCalledWith('Datei konnte nicht entfernt werden.', 'error')
    expect(wrapper.emitted('changed')).toBeUndefined()
  })
})
