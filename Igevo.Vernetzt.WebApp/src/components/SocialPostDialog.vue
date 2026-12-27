<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import { ApiError, api } from '@/services/api'
import { formatDateTime, utcToLocalInput } from '@/services/dates'
import { MAX_CAPTION_LENGTH, socialPostImage, socialPostStatus } from '@/services/socialPosts'
import { useUiStore } from '@/stores/ui'
import type { SocialPostDto, UpdateSocialPostDto } from '@/types/api'

const props = defineProps<{ postId: string }>()
const emit = defineEmits<{ close: []; changed: [] }>()

const ui = useUiStore()
const queryClient = useQueryClient()
const query = useQuery({
  queryKey: computed(() => ['social-posts', props.postId]),
  queryFn: ({ signal }) => api.get<SocialPostDto>(`/api/social-media/posts/${props.postId}`, signal),
  // A reload in the background would overwrite the text being edited.
  refetchOnWindowFocus: false
})

const post = ref<SocialPostDto>()
const page = ref(0)
const busy = ref(false)
const saved = ref('')
// Shown inside the dialog: the global snackbar would cover the buttons in its footer.
const message = ref<{ text: string; failed?: boolean }>()
const form = reactive({
  caption: '',
  scheduled: '',
  events: [] as { eventId: string; label: string; title: string; location: string; selected: boolean; shortTitle: string; shortLocation: string }[],
  excluded: [] as string[]
})

function show(value: SocialPostDto): void {
  post.value = value
  form.caption = value.caption
  form.scheduled = utcToLocalInput(value.scheduledAtUtc)
  form.events = value.events.map((e) => ({
    eventId: e.eventId, title: e.title, location: e.location ?? '', selected: e.selected,
    label: [e.date, e.title, e.organizer && `(${e.organizer})`].filter(Boolean).join(' '),
    shortTitle: e.shortTitle ?? '', shortLocation: e.shortLocation ?? ''
  }))
  form.excluded = value.media.filter((m) => !m.selected).map((m) => m.id)
  page.value = Math.min(page.value, Math.max(0, value.imageCount - 1))
  saved.value = JSON.stringify(form)
}
watch(() => query.data.value, (value) => { if (value) show(value) }, { immediate: true })

const editable = computed(() => post.value?.status === 0 || post.value?.status === 1)
const dirty = computed(() => JSON.stringify(form) !== saved.value)
const overdue = computed(() => !!post.value && new Date(post.value.scheduledAtUtc) <= new Date())
const selectedEvents = computed(() => form.events.filter((e) => e.selected))

function toggleMedia(id: string, selected: boolean | null): void {
  form.excluded = selected ? form.excluded.filter((other) => other !== id) : [...form.excluded, id]
}

async function run(action: () => Promise<SocialPostDto>, success: string): Promise<boolean> {
  busy.value = true
  message.value = undefined
  try {
    const result = await action()
    queryClient.setQueryData(['social-posts', props.postId], result)
    show(result)
    emit('changed')
    message.value = { text: success }
    return true
  } catch (error) {
    message.value = { text: error instanceof ApiError ? error.message : 'Der Beitrag konnte nicht geändert werden.', failed: true }
    // The content may have changed in the meantime: show the current state, but never drop unsaved input.
    if (!dirty.value) {
      const result = await query.refetch()
      if (result.data) show(result.data)
    }
    return false
  } finally { busy.value = false }
}

const command = (name: string, body?: unknown) => () => api.post<SocialPostDto>(`/api/social-media/posts/${props.postId}/${name}`, body)

function save(regenerateCaption = false): Promise<boolean> {
  const body: UpdateSocialPostDto = {
    caption: regenerateCaption ? '' : form.caption,
    scheduledAtUtc: new Date(form.scheduled).toISOString(),
    excludedMediaIds: form.excluded,
    items: selectedEvents.value.map((e) => ({ eventId: e.eventId, shortTitle: e.shortTitle || null, shortLocation: e.shortLocation || null }))
  }
  return run(() => api.put<SocialPostDto>(`/api/social-media/posts/${props.postId}`, body), regenerateCaption ? 'Text wurde neu erzeugt.' : 'Beitrag wurde gespeichert.')
}

const confirmClose = ref(false)
function close(): void {
  if (dirty.value) confirmClose.value = true
  else emit('close')
}

const confirmDelete = ref(false)
async function remove(): Promise<void> {
  confirmDelete.value = false
  busy.value = true
  try {
    await api.delete(`/api/social-media/posts/${props.postId}`)
    ui.notify('Beitrag wurde endgültig gelöscht.', 'success')
    emit('changed')
    emit('close')
  } catch (error) {
    message.value = { text: error instanceof ApiError ? error.message : 'Der Beitrag konnte nicht gelöscht werden.', failed: true }
  } finally { busy.value = false }
}

async function copyCaption(): Promise<void> {
  try {
    await navigator.clipboard.writeText(form.caption)
    message.value = { text: 'Text wurde kopiert.' }
  } catch { message.value = { text: 'Text konnte nicht kopiert werden.', failed: true } }
}
</script>

<template>
  <v-dialog :model-value="true" :aria-label="post?.title ?? 'Beitrag'" max-width="1100" scrollable persistent @keydown.esc="close">
    <v-card>
      <v-card-item :title="post?.title ?? 'Beitrag'">
        <template v-if="post?.approvedAt" #subtitle>
          Freigabe: {{ post.approvedByName ?? 'unbekannt' }}, {{ formatDateTime(post.approvedAt) }}
        </template>
        <template #append>
          <v-chip v-if="post" size="small" variant="tonal" class="mr-2" :color="socialPostStatus[post.status].color" :prepend-icon="socialPostStatus[post.status].icon">{{ socialPostStatus[post.status].label }}</v-chip>
          <v-btn icon="mdi-close" variant="text" aria-label="Schließen" @click="close" />
        </template>
      </v-card-item>
      <v-divider />
      <v-progress-linear v-if="query.isPending.value" indeterminate />
      <v-card-text v-else-if="!post"><v-alert type="error" variant="tonal">Beitrag konnte nicht geladen werden.</v-alert></v-card-text>
      <v-card-text v-else>
        <v-alert v-if="post.blockingReasons.length" type="warning" variant="tonal" class="mb-3" title="Noch keine Freigabe möglich">
          <div v-for="reason in post.blockingReasons" :key="reason">{{ reason }}</div>
        </v-alert>
        <v-alert v-if="post.needsReview" type="warning" variant="tonal" class="mb-3">Termin oder Vorlage haben sich geändert. Bitte prüfe, ob dein Text noch passt.</v-alert>
        <v-alert v-if="post.warnings.length" type="info" variant="tonal" class="mb-3">
          <div v-for="warning in post.warnings" :key="warning">{{ warning }}</div>
        </v-alert>

        <v-row>
          <v-col cols="12" md="5">
            <template v-if="post.imageCount">
              <img :src="socialPostImage(post.id, page, post.version)" :alt="`Bild ${page + 1} von ${post.imageCount}`" class="post-image">
              <div v-if="post.imageCount > 1" class="d-flex align-center justify-center ga-2 mt-2">
                <v-btn icon="mdi-chevron-left" size="small" variant="text" aria-label="Vorheriges Bild" :disabled="page === 0" @click="page--" />
                <span aria-live="polite">Bild {{ page + 1 }} von {{ post.imageCount }}</span>
                <v-btn icon="mdi-chevron-right" size="small" variant="text" aria-label="Nächstes Bild" :disabled="page >= post.imageCount - 1" @click="page++" />
              </div>
              <v-btn :href="`/api/social-media/posts/${post.id}/archive`" download block variant="tonal" prepend-icon="mdi-download" class="mt-2">Bilder und Text herunterladen</v-btn>
            </template>
            <p v-else class="text-medium-emphasis">Kein Bild vorhanden.</p>
          </v-col>

          <v-col cols="12" md="7">
            <v-textarea v-model="form.caption" label="Text" rows="8" auto-grow max-rows="16" :counter="MAX_CAPTION_LENGTH" :readonly="!editable" />
            <div class="d-flex flex-wrap ga-2 mb-4">
              <v-btn size="small" variant="tonal" prepend-icon="mdi-content-copy" @click="copyCaption">Text kopieren</v-btn>
              <v-btn v-if="editable" size="small" variant="text" prepend-icon="mdi-refresh" :disabled="busy" @click="save(true)">Text neu erzeugen</v-btn>
            </div>
            <v-text-field v-model="form.scheduled" label="Geplant für *" type="datetime-local" :readonly="!editable" />

            <template v-if="post.media.length">
              <h2 class="text-title-medium mt-2">Bilder des Termins</h2>
              <div v-for="media in post.media" :key="media.id" class="d-flex align-center ga-3">
                <v-checkbox :model-value="!form.excluded.includes(media.id)" :label="media.fileName" density="compact" hide-details :disabled="!editable" @update:model-value="toggleMedia(media.id, $event)" />
                <v-spacer />
                <img :src="media.previewUrl" alt="" class="media-thumb">
              </div>
            </template>

            <template v-if="post.kind === 1">
              <h2 class="text-title-medium mt-4">Termine im Monat</h2>
              <p v-if="!form.events.length" class="text-medium-emphasis">In diesem Monat gibt es keine Termine.</p>
              <v-checkbox v-for="item in form.events" :key="item.eventId" v-model="item.selected" :label="item.label" density="compact" hide-details :disabled="!editable" />
            </template>

            <v-expansion-panels v-if="editable && selectedEvents.length && (post.kind === 1 || post.imageCount === 0 || !post.media.some((m) => m.selected))" class="mt-4" variant="accordion">
              <v-expansion-panel title="Kürzere Texte fürs Bild">
                <template #text>
                  <p class="text-body-medium text-medium-emphasis">Ersetzt Titel oder Ort nur im Bild. Der Termin selbst bleibt unverändert.</p>
                  <v-row v-for="item in selectedEvents" :key="item.eventId" density="compact">
                    <v-col cols="12" sm="6"><v-text-field v-model="item.shortTitle" :label="`Titel: ${item.title}`" :placeholder="item.title" maxlength="200" density="compact" hide-details /></v-col>
                    <v-col cols="12" sm="6"><v-text-field v-model="item.shortLocation" :label="`Ort: ${item.title}`" :placeholder="item.location" maxlength="300" density="compact" hide-details /></v-col>
                  </v-row>
                </template>
              </v-expansion-panel>
            </v-expansion-panels>
          </v-col>
        </v-row>
      </v-card-text>
      <v-divider />
      <v-card-text v-if="post && editable && overdue" class="py-2 text-body-medium">Der geplante Zeitpunkt ist bereits vorbei. Veröffentliche den Beitrag nach der Freigabe zeitnah.</v-card-text>
      <v-card-actions v-if="post" class="flex-wrap">
        <v-btn v-if="editable" color="error" :disabled="busy" @click="run(command('discard'), 'Beitrag wurde verworfen.')">Verwerfen</v-btn>
        <v-btn v-if="post.status === 3" color="error" :disabled="busy" @click="confirmDelete = true">Endgültig löschen</v-btn>
        <div role="status" class="flex-grow-1 px-2 text-body-medium">
          <template v-if="message"><v-icon :icon="message.failed ? 'mdi-alert-circle-outline' : 'mdi-check'" :color="message.failed ? 'error' : 'success'" size="small" /> {{ message.text }}</template>
        </div>
        <v-btn v-if="post.status === 3" :loading="busy" @click="run(command('reopen'), 'Beitrag ist wieder ein Entwurf.')">Wiederherstellen</v-btn>
        <v-btn v-if="post.status === 1" :disabled="busy || dirty" @click="run(command('reopen'), 'Freigabe wurde zurückgezogen.')">Freigabe zurückziehen</v-btn>
        <v-btn v-if="editable && dirty" color="primary" variant="flat" :loading="busy" :disabled="!form.scheduled" @click="save()">{{ post.status === 1 ? 'Speichern und Freigabe aufheben' : 'Speichern' }}</v-btn>
        <v-btn v-if="post.status === 0 && !dirty" color="success" variant="flat" :loading="busy" :disabled="post.blockingReasons.length > 0" @click="run(command('approve', { version: post.version }), 'Beitrag wurde freigegeben.')">Freigeben</v-btn>
        <v-btn v-if="post.status === 1 && !dirty" color="primary" variant="flat" :loading="busy" @click="run(command('published'), 'Beitrag wurde als veröffentlicht markiert.')">Als veröffentlicht markieren</v-btn>
      </v-card-actions>
    </v-card>
  </v-dialog>
  <ConfirmDialog v-model="confirmClose" title="Änderungen verwerfen?" text="Du hast den Beitrag geändert, aber noch nicht gespeichert." confirm-text="Verwerfen" @confirm="emit('close')" />
  <ConfirmDialog v-model="confirmDelete" title="Beitrag endgültig löschen?" :text="`„${post?.title}“ wird mit Bildern und Text gelöscht. Das lässt sich nicht rückgängig machen.`" confirm-text="Endgültig löschen" @confirm="remove" />
</template>

<style scoped>
.post-image { display: block; width: 100%; aspect-ratio: 4 / 5; border-radius: 8px; }
.media-thumb { width: 48px; height: 48px; object-fit: cover; border-radius: 4px; }
</style>
