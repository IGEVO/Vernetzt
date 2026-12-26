import { describe, expect, it } from 'vitest'
import { parseLeadDays } from '@/services/socialPosts'

describe('parseLeadDays', () => {
  it('reads separated days without duplicates', () => {
    expect(parseLeadDays('14, 3')).toEqual([14, 3])
    expect(parseLeadDays('7;7 0')).toEqual([7, 0])
    expect(parseLeadDays('')).toEqual([])
  })
  it('rejects everything else', () => {
    for (const value of ['91', '-1', '1.5', 'x', '1,2,3,4,5,6']) expect(parseLeadDays(value)).toBeNull()
  })
})
