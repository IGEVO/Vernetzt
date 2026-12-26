<script setup lang="ts">
import { ref } from 'vue'
import { ApiError, api } from '@/services/api'
import { useUiStore } from '@/stores/ui'
import type { SocialAsset } from '@/types/api'

/** Background image or font of the social media template; uploads and removals take effect immediately. */
const props = defineProps<{ asset: SocialAsset; label: string; fallback: string; uploaded: boolean }>()
const emit = defineEmits<{ changed: [uploaded: boolean] }>()

const ui = useUiStore()
const busy = ref(false)
const input = ref<HTMLInputElement>()

async function upload(event: Event): Promise<void> {
  const target = event.target as HTMLInputElement
  const file = target.files?.[0]
  target.value = ''
  if (!file) return
  const limit = props.asset < 2 ? 7 : 5
  if (file.size > limit * 1024 * 1024) { ui.notify(`Die Datei ist zu groß (maximal ${limit} MB).`, 'warning'); return }
  busy.value = true
  try {
    const form = new FormData()
    form.append('file', file)
    await api.postForm(`/api/social-media/settings/files/${props.asset}`, form)
    ui.notify('Datei wurde hochgeladen.', 'success')
    emit('changed', true)
  } catch (error) {
    ui.notify(error instanceof ApiError ? error.message : 'Datei konnte nicht hochgeladen werden.', 'error')
  } finally { busy.value = false }
}

async function remove(): Promise<void> {
  busy.value = true
  try {
    await api.delete(`/api/social-media/settings/files/${props.asset}`)
    ui.notify('Datei wurde entfernt.', 'success')
    emit('changed', false)
  } catch { ui.notify('Datei konnte nicht entfernt werden.', 'error') } finally { busy.value = false }
}
</script>

<template>
  <div class="d-flex flex-wrap align-center ga-2 py-1">
    <v-icon :icon="asset < 2 ? 'mdi-image-outline' : 'mdi-format-font'" class="mr-1" />
    <div class="flex-grow-1">
      <div>{{ label }}</div>
      <div class="text-body-small text-medium-emphasis">{{ uploaded ? 'Eigene Datei' : fallback }}</div>
    </div>
    <input ref="input" type="file" hidden :aria-label="label" :accept="asset < 2 ? 'image/jpeg,image/png,image/webp' : '.ttf,.otf'" @change="upload">
    <v-btn v-if="uploaded" size="small" variant="text" color="error" :disabled="busy" :aria-label="`${label} entfernen`" @click="remove">Entfernen</v-btn>
    <v-btn size="small" variant="tonal" :loading="busy" :aria-label="`${label} hochladen`" @click="input?.click()">{{ uploaded ? 'Ersetzen' : 'Hochladen' }}</v-btn>
  </div>
</template>
