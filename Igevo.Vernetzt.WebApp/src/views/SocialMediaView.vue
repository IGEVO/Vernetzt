<script setup lang="ts">
import { computed, ref } from 'vue'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import PageHeader from '@/components/PageHeader.vue'
import SocialPostDialog from '@/components/SocialPostDialog.vue'
import { ApiError, api, toQuery } from '@/services/api'
import { formatDate, formatDateTime } from '@/services/dates'
import { socialPostImage, socialPostStatus } from '@/services/socialPosts'
import { useAuthStore } from '@/stores/auth'
import { useUiStore } from '@/stores/ui'
import type { EventDto, SocialPostDto, SocialPostSummaryDto } from '@/types/api'

const ui = useUiStore()
const queryClient = useQueryClient()
const systemAdmin = computed(() => useAuthStore().hasRole('SystemAdmin'))
const tab = ref<'open' | 'published' | 'discarded'>('open')
const emptyText = {
  open: 'Keine offenen Beiträge.',
  published: 'Noch keine veröffentlichten Beiträge.',
  discarded: 'Keine verworfenen Beiträge.'
}
const openId = ref<string | null>(null)

const posts = useQuery({ queryKey: ['social-posts'], queryFn: ({ signal }) => api.get<SocialPostSummaryDto[]>('/api/social-media/posts', signal) })
/** Open posts: next one first; the others: latest first (order of the server). */
const visible = computed(() => {
  const all = posts.data.value ?? []
  if (tab.value === 'open') return all.filter((p) => p.status < 2).reverse()
  return all.filter((p) => p.status === (tab.value === 'published' ? 2 : 3))
})

const refresh = () => queryClient.invalidateQueries({ queryKey: ['social-posts'], exact: true })

// ─── New post ──────────────────────────────────────────────────────────────

const createDialog = ref(false)
const creating = ref(false)
const kind = ref<'month' | 'event'>('month')
const month = ref('')
const eventId = ref<string | null>(null)
const from = ref('')

const events = useQuery({
  queryKey: computed(() => ['social-post-events', from.value]),
  queryFn: ({ signal }) => api.get<EventDto[]>(`/api/events/public/global${toQuery({ highlightsOnly: false, fromUtc: from.value })}`, signal),
  enabled: computed(() => createDialog.value && kind.value === 'event')
})
const eventItems = computed(() => (events.data.value ?? []).map((e) => ({ value: e.id, title: `${formatDate(e.startUtc)} ${e.title}${e.isHighlight ? ' ★' : ''}` })))

function openCreate(): void {
  const next = new Date()
  from.value = next.toISOString()
  next.setDate(1)
  next.setMonth(next.getMonth() + 1)
  month.value = `${next.getFullYear()}-${String(next.getMonth() + 1).padStart(2, '0')}`
  eventId.value = null
  createDialog.value = true
}

async function create(): Promise<void> {
  creating.value = true
  try {
    const post = await api.post<SocialPostDto>('/api/social-media/posts', kind.value === 'month' ? { month: `${month.value}-01` } : { eventId: eventId.value })
    createDialog.value = false
    tab.value = 'open'
    openId.value = post.id
    await refresh()
  } catch (error) {
    ui.notify(error instanceof ApiError ? error.message : 'Beitrag konnte nicht erstellt werden.', 'error')
  } finally { creating.value = false }
}
</script>

<template>
  <PageHeader title="Social Media" subtitle="Beiträge für Facebook und Instagram prüfen und freigeben">
    <template #actions>
      <v-btn v-if="systemAdmin" to="/admin/social-media" variant="tonal" prepend-icon="mdi-cog">Einstellungen</v-btn>
      <v-btn color="primary" prepend-icon="mdi-plus" @click="openCreate">Beitrag erstellen</v-btn>
    </template>
  </PageHeader>

  <v-tabs v-model="tab" color="primary" class="mb-4">
    <v-tab value="open">Offen</v-tab>
    <v-tab value="published">Veröffentlicht</v-tab>
    <v-tab value="discarded">Verworfen</v-tab>
  </v-tabs>

  <v-progress-linear v-if="posts.isPending.value" indeterminate />
  <v-alert v-else-if="posts.isError.value" type="error" variant="tonal">Beiträge konnten nicht geladen werden.</v-alert>
  <v-card v-else-if="!visible.length">
    <v-card-text class="text-medium-emphasis">
      {{ emptyText[tab] }}
    </v-card-text>
  </v-card>
  <v-card v-else>
    <v-list lines="two">
      <v-list-item v-for="post in visible" :key="post.id" :title="post.title" @click="openId = post.id">
        <template #prepend>
          <img v-if="post.imageCount" :src="socialPostImage(post.id, 0, post.version)" alt="" class="thumb mr-4" loading="lazy">
          <div v-else class="thumb mr-4 d-flex align-center justify-center"><v-icon icon="mdi-image-off-outline" /></div>
        </template>
        <template #subtitle>
          {{ post.publishedAt ? `Veröffentlicht: ${formatDateTime(post.publishedAt)}` : `Geplant: ${formatDateTime(post.scheduledAtUtc)}` }}
        </template>
        <template #append>
          <v-chip v-if="post.needsReview" size="small" color="warning" variant="tonal" class="mr-2">Bitte prüfen</v-chip>
          <v-chip size="small" variant="tonal" :color="socialPostStatus[post.status].color" :prepend-icon="socialPostStatus[post.status].icon">{{ socialPostStatus[post.status].label }}</v-chip>
        </template>
      </v-list-item>
    </v-list>
  </v-card>

  <SocialPostDialog v-if="openId" :key="openId" :post-id="openId" @close="openId = null" @changed="refresh" />

  <v-dialog v-model="createDialog" aria-label="Beitrag erstellen" max-width="560">
    <v-card title="Beitrag erstellen">
      <v-form @submit.prevent="create">
        <v-card-text>
          <v-btn-toggle v-model="kind" mandatory variant="outlined" color="primary" density="comfortable" class="mb-4">
            <v-btn value="month" prepend-icon="mdi-calendar-month">Monatsübersicht</v-btn>
            <v-btn value="event" prepend-icon="mdi-calendar-star">Einzelner Termin</v-btn>
          </v-btn-toggle>
          <v-text-field v-if="kind === 'month'" v-model="month" type="month" label="Monat *" hint="Format JJJJ-MM. Alle Highlights des Monats sind vorausgewählt." persistent-hint />
          <v-autocomplete v-else v-model="eventId" :items="eventItems" :loading="events.isFetching.value" label="Termin *" no-data-text="Keine kommenden Termine" />
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn @click="createDialog = false">Abbrechen</v-btn>
          <v-btn type="submit" color="primary" variant="flat" :loading="creating" :disabled="kind === 'month' ? !/^\d{4}-\d{2}$/.test(month) : !eventId">Erstellen</v-btn>
        </v-card-actions>
      </v-form>
    </v-card>
  </v-dialog>
</template>

<style scoped>
.thumb { width: 56px; height: 70px; object-fit: cover; border-radius: 4px; background: rgb(var(--v-theme-surface-variant)); }
</style>
