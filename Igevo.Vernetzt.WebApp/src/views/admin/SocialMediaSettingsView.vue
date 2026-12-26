<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { useQuery } from '@tanstack/vue-query'
import { onBeforeRouteLeave } from 'vue-router'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import PageHeader from '@/components/PageHeader.vue'
import SocialAssetField from '@/components/admin/SocialAssetField.vue'
import { ApiError, api } from '@/services/api'
import { MAX_CAPTION_LENGTH, parseLeadDays } from '@/services/socialPosts'
import { useAuthStore } from '@/stores/auth'
import { useUiStore } from '@/stores/ui'
import type { SocialAsset, SocialSettingsDto, SocialSettingsResultDto, SocialTemplateDto } from '@/types/api'

const auth = useAuthStore()
const ui = useUiStore()
const query = useQuery({
  queryKey: ['admin', 'social-media'],
  queryFn: ({ signal }) => api.get<SocialSettingsResultDto>('/api/social-media/settings', signal),
  // A reload in the background would overwrite unsaved input.
  refetchOnWindowFocus: false
})
const tab = ref<'schedule' | 'texts' | 'template'>('schedule')
const model = ref<SocialSettingsDto>()
const assets = ref<SocialAsset[]>([])
const leadDays = ref('')
const saving = ref(false)
const saved = ref('')

const snapshot = () => JSON.stringify([model.value, leadDays.value])
const dirty = computed(() => !!model.value && snapshot() !== saved.value)
const parsedLeadDays = computed(() => parseLeadDays(leadDays.value))

watch(() => query.data.value, (data) => {
  if (!data) return
  // Query data is a reactive proxy, which structuredClone() cannot clone.
  model.value = JSON.parse(JSON.stringify(data.settings)) as SocialSettingsDto
  assets.value = [...data.assets]
  leadDays.value = data.settings.eventLeadDays.join(', ')
  saved.value = snapshot()
}, { immediate: true })

async function save(): Promise<void> {
  if (!model.value || !parsedLeadDays.value) return
  saving.value = true
  try {
    const sent = snapshot()
    await api.put('/api/social-media/settings', { ...model.value, eventLeadDays: parsedLeadDays.value })
    saved.value = sent
    ui.notify('Einstellungen wurden gespeichert.', 'success')
  } catch (error) {
    ui.notify(error instanceof ApiError ? error.message : 'Einstellungen konnten nicht gespeichert werden.', 'error')
  } finally { saving.value = false }
}

// ─── Leaving with unsaved changes ──────────────────────────────────────────

const leaveDialog = ref(false)
let answer: ((leave: boolean) => void) | undefined
function decide(leave: boolean): void {
  leaveDialog.value = false
  answer?.(leave)
}
// After a logout there is nothing left to return to.
onBeforeRouteLeave(() => {
  if (!dirty.value || !auth.isAuthenticated) return true
  leaveDialog.value = true
  return new Promise<boolean>((resolve) => { answer = resolve })
})

/** Closing or reloading the tab: only the browser's own question is possible here. */
function warnBeforeUnload(event: BeforeUnloadEvent): void { if (dirty.value) event.preventDefault() }
window.addEventListener('beforeunload', warnBeforeUnload)
onBeforeUnmount(() => window.removeEventListener('beforeunload', warnBeforeUnload))

// ─── Schedule ──────────────────────────────────────────────────────────────

const days = (count: number) => count === 1 ? '1 Tag' : `${count} Tage`
const eventSummary = computed(() => {
  if (!parsedLeadDays.value || !model.value) return ''
  if (!parsedLeadDays.value.length) return 'Für einzelne Highlights entstehen keine Entwürfe.'
  const list = [...parsedLeadDays.value].sort((a, b) => b - a).map((day) => day === 0 ? 'am Tag selbst' : `${days(day)} vorher`)
  return `Je Highlight ${list.length === 1 ? 'ein Beitrag' : `${list.length} Beiträge`}: ${list.join(', ')}, jeweils um ${model.value.postTime} Uhr.`
})
const monthSummary = computed(() => {
  if (!model.value?.monthlyEnabled) return 'Es entstehen keine Monatsübersichten.'
  const lead = model.value.monthlyLeadDays
  return `Ein Beitrag je Monat: ${lead === 0 ? 'am Monatsersten' : `${days(lead)} vor Monatsbeginn`} um ${model.value.postTime} Uhr.`
})

// ─── Texts ─────────────────────────────────────────────────────────────────

const texts: { key: 'eventCaption' | 'monthlyCaption'; title: string; hint: string; placeholders: string[] }[] = [
  { key: 'eventCaption', title: 'Einzelner Termin', hint: 'Zeilen, zu denen der Termin keine Angabe hat, entfallen.', placeholders: ['{titel}', '{datum}', '{uhrzeit}', '{ort}', '{verein}', '{beschreibung}', '{link}'] },
  { key: 'monthlyCaption', title: 'Monatsübersicht', hint: '{termine} wird zur Liste aller ausgewählten Termine.', placeholders: ['{monat}', '{jahr}', '{termine}'] }
]

/** Inserts a placeholder at the cursor of the text field. */
async function insert(key: 'eventCaption' | 'monthlyCaption', placeholder: string): Promise<void> {
  const area = document.getElementById(`social-${key}`) as HTMLTextAreaElement | null
  if (!model.value || !area) return
  const start = area.selectionStart
  model.value[key] = model.value[key].slice(0, start) + placeholder + model.value[key].slice(area.selectionEnd)
  await nextTick()
  area.focus()
  area.setSelectionRange(start + placeholder.length, start + placeholder.length)
}

// ─── Template ──────────────────────────────────────────────────────────────

type NumberKey = { [K in keyof SocialTemplateDto]: SocialTemplateDto[K] extends number ? K : never }[keyof SocialTemplateDto]
type ColorKey = 'monthColor' | 'yearColor' | 'dateColor' | 'eventTitleColor' | 'detailColor'
interface TemplatePage {
  title: string; description: string; background: SocialAsset; align?: boolean
  area: { key: NumberKey; label: string }[]
  /** `color` is missing where the text shares the color of the row above. */
  styles: { label: string; size: NumberKey; color?: ColorKey }[]
}
const pages: TemplatePage[] = [
  {
    title: 'Titelseite', description: 'Monat und Jahr', background: 0, align: true,
    area: [{ key: 'titleX', label: 'Abstand links' }, { key: 'titleY', label: 'Abstand oben' }, { key: 'titleWidth', label: 'Breite' }],
    styles: [{ label: 'Monat', size: 'monthSize', color: 'monthColor' }, { label: 'Jahr', size: 'yearSize', color: 'yearColor' }]
  },
  {
    title: 'Terminseiten', description: 'Datum, Titel, Uhrzeit, Ort und Verein', background: 1,
    area: [{ key: 'eventsX', label: 'Abstand links' }, { key: 'eventsY', label: 'Abstand oben' }, { key: 'eventsWidth', label: 'Breite' }, { key: 'eventsHeight', label: 'Höhe' }],
    styles: [
      { label: 'Datum', size: 'dateSize', color: 'dateColor' }, { label: 'Titel', size: 'eventTitleSize', color: 'eventTitleColor' },
      { label: 'Uhrzeit und Ort', size: 'detailSize', color: 'detailColor' }, { label: 'Verein', size: 'organizerSize' }
    ]
  }
]
const fonts: { asset: SocialAsset; label: string }[] = [{ asset: 2, label: 'Schrift normal' }, { asset: 3, label: 'Schrift fett' }, { asset: 4, label: 'Schrift kursiv' }]
const alignments = [{ value: 'left', title: 'Links' }, { value: 'center', title: 'Mitte' }, { value: 'right', title: 'Rechts' }]

/** Always sets a new array, so that the preview is also loaded again after a file was replaced. */
function assetChanged(asset: SocialAsset, uploaded: boolean): void {
  assets.value = [...assets.value.filter((other) => other !== asset), ...(uploaded ? [asset] : [])]
}

const preview = ref<string[]>([])
const previewError = ref('')
const previewBusy = ref(false)
let timer: ReturnType<typeof setTimeout> | undefined
let controller: AbortController | undefined

async function loadPreview(): Promise<void> {
  if (!model.value) return
  controller?.abort()
  const current = controller = new AbortController()
  previewBusy.value = true
  try {
    preview.value = (await api.post<string[]>('/api/social-media/settings/preview', model.value.template, current.signal)).map((image) => `data:image/jpeg;base64,${image}`)
    previewError.value = ''
  } catch (error) {
    if (!current.signal.aborted) previewError.value = error instanceof ApiError ? error.message : 'Vorschau konnte nicht erstellt werden.'
  } finally { if (current === controller) previewBusy.value = false }
}
watch([() => model.value?.template, assets], () => {
  clearTimeout(timer)
  timer = setTimeout(loadPreview, 500)
}, { deep: true })
onBeforeUnmount(() => { clearTimeout(timer); controller?.abort() })
</script>

<template>
  <PageHeader title="Social-Media-Einstellungen" subtitle="Wann Entwürfe entstehen, was darin steht und wie die Monatsübersicht aussieht">
    <template #actions><v-btn to="/social-media" variant="tonal" prepend-icon="mdi-bullhorn-outline">Zu den Beiträgen</v-btn></template>
  </PageHeader>

  <v-progress-linear v-if="query.isPending.value" indeterminate />
  <v-alert v-else-if="!model" type="error" variant="tonal">Social-Media-Einstellungen konnten nicht geladen werden.</v-alert>
  <v-form v-else class="social-settings" @submit.prevent="save">
    <v-tabs v-model="tab" color="primary" class="mb-4">
      <v-tab value="schedule" prepend-icon="mdi-calendar-clock">Zeitplan</v-tab>
      <v-tab value="texts" prepend-icon="mdi-text">Texte</v-tab>
      <v-tab value="template" prepend-icon="mdi-palette-outline">Vorlage</v-tab>
    </v-tabs>

    <v-row v-if="tab === 'schedule'">
      <v-col cols="12">
        <v-card>
          <v-card-text class="pt-3">
            <v-switch v-model="model.enabled" color="primary" label="Entwürfe automatisch erstellen" hide-details />
            <p class="mb-0">{{ model.enabled ? `Ein Entwurf entsteht ${days(model.draftDays)} vor dem geplanten Posten. Veröffentlicht wird er erst nach einer Freigabe.` : 'Ausgeschaltet: Entwürfe entstehen nur von Hand über „Beitrag erstellen“.' }}</p>
          </v-card-text>
        </v-card>
      </v-col>
      <v-col cols="12" md="6">
        <v-card height="100%" title="Einzelne Highlights" prepend-icon="mdi-star-outline">
          <v-card-text class="pt-3">
            <v-text-field v-model="leadDays" label="Tage vor dem Termin" placeholder="14, 3" :error-messages="parsedLeadDays ? [] : ['Höchstens fünf Zahlen von 0 bis 90, mit Komma getrennt']" hide-details="auto" />
            <p class="mt-3 mb-0" aria-live="polite">{{ eventSummary }}</p>
          </v-card-text>
        </v-card>
      </v-col>
      <v-col cols="12" md="6">
        <v-card height="100%" title="Monatsübersicht" prepend-icon="mdi-calendar-month">
          <template #append><v-switch v-model="model.monthlyEnabled" color="primary" aria-label="Monatsübersicht erstellen" density="compact" hide-details /></template>
          <v-card-text class="pt-3">
            <v-text-field v-model.number="model.monthlyLeadDays" type="number" min="0" max="28" label="Tage vor Monatsbeginn" :disabled="!model.monthlyEnabled" hide-details />
            <p class="mt-3 mb-0" aria-live="polite">{{ monthSummary }}</p>
          </v-card-text>
        </v-card>
      </v-col>
      <v-col cols="12">
        <v-card title="Für alle Beiträge" prepend-icon="mdi-tune">
          <v-card-text class="pt-3">
            <v-row>
              <v-col cols="12" sm="6" md="3"><v-text-field v-model="model.postTime" type="time" label="Uhrzeit" hide-details /></v-col>
              <v-col cols="12" sm="6" md="3"><v-text-field v-model.number="model.draftDays" type="number" min="1" max="60" label="Zeit für die Freigabe" suffix="Tage" hide-details /></v-col>
              <v-col cols="12" md="6"><v-text-field v-model="model.notificationEmail" type="email" label="Neue Entwürfe melden an" placeholder="Ansprechpartner aus den Systemeinstellungen" persistent-placeholder hint="E-Mail-Adresse für Hinweise auf neue Entwürfe und aufgehobene Freigaben. Leer: Es gilt der Ansprechpartner aus den Systemeinstellungen." persistent-hint /></v-col>
            </v-row>
          </v-card-text>
        </v-card>
      </v-col>
    </v-row>

    <v-row v-else-if="tab === 'texts'">
      <v-col v-for="text in texts" :key="text.key" cols="12" md="6">
        <v-card height="100%" :title="text.title">
          <v-card-text class="pt-3">
            <v-textarea :id="`social-${text.key}`" v-model="model[text.key]" :aria-label="`Text: ${text.title}`" rows="10" auto-grow :maxlength="MAX_CAPTION_LENGTH" hide-details />
            <div class="mt-4 mb-2">Platzhalter einfügen:</div>
            <div class="d-flex flex-wrap ga-2 mb-3">
              <v-btn v-for="placeholder in text.placeholders" :key="placeholder" size="small" variant="tonal" class="text-none" @click="insert(text.key, placeholder)">{{ placeholder }}</v-btn>
            </div>
            <p class="mb-0">{{ text.hint }}</p>
          </v-card-text>
        </v-card>
      </v-col>
    </v-row>

    <v-row v-else>
      <v-col cols="12" md="7">
        <p>Alle Maße in Pixeln, das Bild ist 1080 × 1350 groß. Schriftgrößen sind Höchstwerte: Lange Texte verkleinert Vernetzt automatisch.</p>
        <v-expansion-panels :model-value="0">
          <v-expansion-panel v-for="page in pages" :key="page.title">
            <v-expansion-panel-title><strong class="mr-2">{{ page.title }}</strong> {{ page.description }}</v-expansion-panel-title>
            <v-expansion-panel-text>
              <SocialAssetField :asset="page.background" :label="`Hintergrund ${page.title}`" fallback="Einfarbig" :uploaded="assets.includes(page.background)" @changed="assetChanged(page.background, $event)" />

              <h2 class="text-title-small mt-4 mb-3">Textbereich</h2>
              <v-row density="compact">
                <v-col v-for="field in page.area" :key="field.key" cols="6" sm="3"><v-text-field v-model.number="model.template[field.key]" type="number" :label="field.label" density="compact" hide-details /></v-col>
                <v-col v-if="page.align" cols="6" sm="3"><v-select v-model="model.template.titleAlign" :items="alignments" label="Ausrichtung" density="compact" hide-details /></v-col>
              </v-row>

              <h2 class="text-title-small mt-4 mb-3">Schriftgröße und Farbe</h2>
              <div v-for="style in page.styles" :key="style.size" class="style-row">
                <span>{{ style.label }}</span>
                <v-text-field v-model.number="model.template[style.size]" type="number" :aria-label="`Schriftgröße ${style.label}`" suffix="px" density="compact" hide-details />
                <input v-if="style.color" v-model="model.template[style.color]" type="color" :aria-label="`Farbe ${style.label}`">
                <span v-else class="text-body-small">wie Ort</span>
              </div>
            </v-expansion-panel-text>
          </v-expansion-panel>
          <v-expansion-panel>
            <v-expansion-panel-title><strong class="mr-2">Allgemein</strong> Schriften und Hintergrundfarbe</v-expansion-panel-title>
            <v-expansion-panel-text>
              <SocialAssetField v-for="font in fonts" :key="font.asset" :asset="font.asset" :label="font.label" fallback="Jost (mitgeliefert)" :uploaded="assets.includes(font.asset)" @changed="assetChanged(font.asset, $event)" />
              <p class="mt-2">Für eigene Schriften brauchst du eine passende Lizenz.</p>
              <label class="d-flex align-center ga-3"><input v-model="model.template.backgroundColor" type="color"> Hintergrundfarbe für Seiten ohne Hintergrundbild</label>
            </v-expansion-panel-text>
          </v-expansion-panel>
        </v-expansion-panels>
      </v-col>
      <v-col cols="12" md="5">
        <v-card title="Vorschau mit Beispielterminen" class="preview-card">
          <v-progress-linear :active="previewBusy" indeterminate />
          <v-card-text>
            <v-alert v-if="previewError" type="warning" variant="tonal" class="mb-2">{{ previewError }}</v-alert>
            <div class="preview"><img v-for="(image, index) in preview" :key="index" :src="image" :alt="index === 0 ? 'Vorschau der Titelseite' : `Vorschau der Terminseite ${index}`"></div>
          </v-card-text>
        </v-card>
      </v-col>
    </v-row>

    <v-card class="save-bar mt-4" elevation="4">
      <v-card-actions class="px-4">
        <span role="status">{{ !parsedLeadDays ? 'Bitte die Tage im Reiter „Zeitplan“ korrigieren.' : dirty ? 'Nicht gespeicherte Änderungen' : 'Alles gespeichert' }}</span>
        <v-spacer />
        <v-btn type="submit" color="primary" variant="flat" :loading="saving" :disabled="!dirty || !parsedLeadDays">Speichern</v-btn>
      </v-card-actions>
    </v-card>
  </v-form>
  <ConfirmDialog :model-value="leaveDialog" title="Änderungen verwerfen?" text="Du hast Einstellungen geändert, aber noch nicht gespeichert." confirm-text="Verwerfen" @update:model-value="decide(false)" @confirm="decide(true)" />
</template>

<style scoped>
.save-bar { position: sticky; bottom: 8px; z-index: 2; }
.preview-card { position: sticky; top: 80px; }
.preview { display: grid; grid-template-columns: repeat(2, 1fr); gap: 8px; }
.preview img { width: 100%; border-radius: 8px; }
.style-row { display: grid; grid-template-columns: 1fr 130px 64px; align-items: center; gap: 12px; margin-bottom: 8px; }
input[type="color"] { width: 44px; height: 36px; }
</style>
