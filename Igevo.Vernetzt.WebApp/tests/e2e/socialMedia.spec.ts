import { data, expect, expectAccessible, fail, snackbar, test } from './support/fixtures'
import type { SocialPostDto, SocialSettingsResultDto, UpdateSocialPostDto } from '../../src/types/api'

const post = (overrides: Partial<SocialPostDto> = {}): SocialPostDto => ({
  id: 'p1', kind: 1, status: 0, title: 'Monatsübersicht Februar 2027', scheduledAtUtc: '2027-01-29T09:00:00Z',
  imageCount: 2, needsReview: false, version: 'v1', publishedAt: null, caption: 'Veranstaltungen im Februar', warnings: [], blockingReasons: [], media: [],
  events: [
    { eventId: 'e1', title: 'Prunksitzung', location: 'Erika-Muster-Halle', organizer: 'MKC', date: '07.02.', isHighlight: true, selected: true },
    { eventId: 'e2', title: 'Plauderbank', location: 'Marktplatz', organizer: 'TSV', date: '19.02.', isHighlight: false, selected: false }
  ],
  approvedAt: null, approvedByName: null, ...overrides
})

test.describe('Social Media', () => {
  let current: SocialPostDto

  test.beforeEach(async ({ api, signIn, page }) => {
    current = post()
    await signIn(data.manager())
    api
      .get('/api/social-media/posts', () => [current])
      .get('/api/social-media/posts/:id', () => current)
      .put('/api/social-media/posts/:id', ({ body }) => {
        const update = body as UpdateSocialPostDto
        current = { ...current, status: 0, version: `${current.version}x`, caption: update.caption, approvedAt: null, events: current.events.map((e) => ({ ...e, selected: update.items.some((i) => i.eventId === e.eventId) })) }
        return current
      })
      .post('/api/social-media/posts/:id/approve', () => (current = { ...current, status: 1, approvedAt: '2027-01-25T09:00:00Z', approvedByName: 'Mo Manager' }))
    // Image requests are not JSON; one pixel is enough.
    await page.route('**/api/social-media/posts/*/images/*', (route) => route.fulfill({ contentType: 'image/gif', body: Buffer.from('R0lGODlhAQABAAAAACH5BAEKAAEALAAAAAABAAEAAAICTAEAOw==', 'base64') }))
  })

  test('Entwurf bearbeiten und freigeben; eine spätere Änderung hebt die Freigabe auf', async ({ page, api }) => {
    await page.goto('/social-media')
    await page.getByText('Monatsübersicht Februar 2027').click()
    const dialog = page.getByRole('dialog')
    await expect(dialog.getByRole('button', { name: 'Freigeben' })).toBeEnabled()
    await expectAccessible(page, '.v-dialog')

    await dialog.getByLabel('19.02. Plauderbank (TSV)').check()
    // Only saved content can be approved.
    await expect(dialog.getByRole('button', { name: 'Freigeben' })).toHaveCount(0)
    await dialog.getByRole('button', { name: 'Speichern' }).click()
    await expect(dialog.getByRole('status')).toContainText('Beitrag wurde gespeichert.')
    expect(api.lastBody<UpdateSocialPostDto>('PUT', '/api/social-media/posts/p1')).toEqual({
      caption: 'Veranstaltungen im Februar', scheduledAtUtc: '2027-01-29T09:00:00.000Z', excludedMediaIds: [],
      items: [{ eventId: 'e1', shortTitle: null, shortLocation: null }, { eventId: 'e2', shortTitle: null, shortLocation: null }]
    })

    await dialog.getByRole('button', { name: 'Freigeben' }).click()
    await expect(dialog.getByRole('status')).toContainText('Beitrag wurde freigegeben.')
    expect(api.lastBody('POST', '/api/social-media/posts/p1/approve')).toEqual({ version: 'v1x' })
    await expect(dialog.getByText('Freigabe: Mo Manager')).toBeVisible()

    await dialog.getByRole('textbox', { name: 'Text', exact: true }).fill('Neuer Text')
    await dialog.getByRole('button', { name: 'Schließen' }).click()
    const confirm = page.getByRole('dialog').filter({ hasText: 'Änderungen verwerfen?' })
    await confirm.getByRole('button', { name: 'Abbrechen' }).click()
    await expect(confirm).toBeHidden()
    await dialog.getByRole('button', { name: 'Speichern und Freigabe aufheben' }).click()
    await expect(dialog.getByRole('button', { name: 'Freigeben' })).toBeVisible()
  })

  test('Hinderungsgründe sperren die Freigabe; veraltete Fassung wird neu geladen', async ({ page, api }) => {
    current = post({ blockingReasons: ['Der Beitrag enthält keine Termine.'] })
    await page.goto('/social-media')
    await page.getByText('Monatsübersicht Februar 2027').click()
    const dialog = page.getByRole('dialog')
    await expect(dialog.getByText('Der Beitrag enthält keine Termine.')).toBeVisible()
    await expect(dialog.getByRole('button', { name: 'Freigeben' })).toBeDisabled()
    await dialog.getByRole('button', { name: 'Schließen' }).click()

    current = post()
    api.post('/api/social-media/posts/:id/approve', () => {
      current = post({ version: 'v2', caption: 'Geänderter Text' })
      return fail(400, 'Der Beitrag hat sich inzwischen geändert. Bitte prüfe ihn noch einmal.')
    })
    await page.reload()
    await page.getByText('Monatsübersicht Februar 2027').click()
    await dialog.getByRole('button', { name: 'Freigeben' }).click()
    await expect(page.getByRole('dialog').getByRole('status')).toContainText('inzwischen geändert')
    await expect(dialog.getByRole('textbox', { name: 'Text', exact: true })).toHaveValue('Geänderter Text')
  })

  test('Beitrag für einen Monat erstellen', async ({ page, api }) => {
    api.post('/api/social-media/posts', () => current)
    await page.goto('/social-media')
    await page.getByRole('button', { name: 'Beitrag erstellen' }).click()
    await page.getByLabel('Monat *').fill('2027-02')
    await page.getByRole('button', { name: 'Erstellen', exact: true }).click()
    await expect(page.getByRole('dialog').getByText('Termine im Monat')).toBeVisible()
    expect(api.lastBody('POST', '/api/social-media/posts')).toEqual({ month: '2027-02-01' })
  })

  test('Verworfene Beiträge haben einen eigenen Reiter und werden erst nach Rückfrage gelöscht', async ({ page, api }) => {
    let deleted = false
    current = post({ status: 3 })
    api.get('/api/social-media/posts', () => (deleted ? [] : [current])).delete('/api/social-media/posts/:id', () => (deleted = true))
    await page.goto('/social-media')
    await expect(page.getByText('Keine offenen Beiträge.')).toBeVisible()
    await page.getByRole('tab', { name: 'Veröffentlicht' }).click()
    await expect(page.getByText('Noch keine veröffentlichten Beiträge.')).toBeVisible()
    await page.getByRole('tab', { name: 'Verworfen' }).click()
    await page.getByText('Monatsübersicht Februar 2027').click()

    await page.getByRole('button', { name: 'Endgültig löschen' }).click()
    const confirm = page.getByRole('dialog').filter({ hasText: 'Beitrag endgültig löschen?' })
    await confirm.getByRole('button', { name: 'Abbrechen' }).click()
    await expect(confirm).toBeHidden()
    expect(deleted).toBe(false)
    await page.getByRole('button', { name: 'Endgültig löschen' }).click()
    await confirm.getByRole('button', { name: 'Endgültig löschen' }).click()
    await expect(snackbar(page)).toContainText('Beitrag wurde endgültig gelöscht.')
    await expect(page.getByText('Keine verworfenen Beiträge.')).toBeVisible()
  })

  test('Menü: Beiträge auf erster Ebene nur für Berechtigte, Einstellungen nur für Systemadministratoren', async ({ page, signIn }) => {
    const nav = page.getByRole('navigation')
    await page.goto('/social-media')
    await expect(nav.getByRole('link', { name: 'Social Media', exact: true })).toBeVisible()
    await expect(page.getByRole('link', { name: 'Einstellungen', exact: true })).toHaveCount(0)
    await page.goto('/admin/social-media')
    await expect(page).toHaveURL(/\/forbidden$/)

    await signIn(data.user())
    await page.goto('/')
    await expect(nav.getByRole('link', { name: 'Kalender' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Social Media' })).toHaveCount(0)
    await page.goto('/social-media')
    await expect(page).toHaveURL(/\/forbidden$/)
  })

  test('Einstellungen: Zeitplan, Texte und Vorlage mit Vorschau', async ({ page, api, signIn }) => {
    await signIn(data.admin())
    api
      .get('/api/social-media/settings', data.socialSettings())
      .post('/api/social-media/settings/preview', ['R0lGODlhAQABAAAAACH5BAEKAAEALAAAAAABAAEAAAICTAEAOw=='])
      .put('/api/social-media/settings', ({ body }) => ({ settings: body, assets: [] } as unknown as SocialSettingsResultDto))
    // Vuetify's default grey of subtitles and hints has a contrast of 4.29 in the whole app; to be raised in the theme.
    const accessible = () => expectAccessible(page, '.social-settings', ['color-contrast'])
    await page.goto('/admin/social-media')
    const saveButton = page.getByRole('button', { name: 'Speichern' })
    await expect(saveButton).toBeDisabled()
    // Stays visible at the lower edge of the window.
    await expect(saveButton).toBeInViewport({ ratio: 1 })
    await expect(page.getByText('Je Highlight 2 Beiträge: 14 Tage vorher, 3 Tage vorher, jeweils um 10:00 Uhr.')).toBeVisible()
    await accessible()

    await page.getByLabel('Tage vor dem Termin').fill('abc')
    await page.getByRole('tab', { name: 'Texte' }).click()
    await expect(page.getByText('Bitte die Tage im Reiter „Zeitplan“ korrigieren.')).toBeVisible()
    await expect(saveButton).toBeDisabled()
    await page.getByRole('tab', { name: 'Zeitplan' }).click()
    await page.getByLabel('Tage vor dem Termin').fill('10, 2')

    await page.getByRole('tab', { name: 'Texte' }).click()
    await page.getByLabel('Text: Monatsübersicht').fill('Termine ')
    await page.getByRole('button', { name: '{monat}' }).click()
    await expect(page.getByLabel('Text: Monatsübersicht')).toHaveValue('Termine {monat}')
    await accessible()

    await page.getByRole('tab', { name: 'Vorlage' }).click()
    await expect(page.getByAltText('Vorschau der Titelseite')).toBeVisible()
    await page.getByRole('button', { name: /^Terminseiten/ }).click()
    await page.getByLabel('Schriftgröße Datum').fill('90')
    await expect.poll(() => api.lastBody('POST', '/api/social-media/settings/preview')).toMatchObject({ dateSize: 90 })
    await accessible()

    await page.getByRole('link', { name: 'Zu den Beiträgen' }).click()
    const confirm = page.getByRole('dialog').filter({ hasText: 'Änderungen verwerfen?' })
    await confirm.getByRole('button', { name: 'Abbrechen' }).click()
    await expect(confirm).toBeHidden()
    await expect(page).toHaveURL(/\/admin\/social-media$/)
    await expect(page.getByLabel('Schriftgröße Datum')).toHaveValue('90')

    await saveButton.click()
    await expect(page.getByText('Alles gespeichert')).toBeVisible()
    expect(api.lastBody('PUT', '/api/social-media/settings')).toMatchObject({ eventLeadDays: [10, 2], monthlyCaption: 'Termine {monat}', template: { dateSize: 90 } })

    await page.getByLabel('Schriftgröße Datum').fill('80')
    await page.getByRole('link', { name: 'Zu den Beiträgen' }).click()
    await confirm.getByRole('button', { name: 'Verwerfen' }).click()
    await expect(page).toHaveURL(/\/social-media$/)
    await expect(page.getByRole('heading', { name: 'Social Media', exact: true })).toBeVisible()
  })
})
