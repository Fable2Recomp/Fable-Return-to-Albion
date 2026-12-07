// refii - Fable 3's HUD text boxes (TopBox, the corner counters, the subtitles) and the TopBox's
// message queue, stated at the calls that carry them, for Godot's Fable3HudRegistry.
//
// Every address is the Fable 3 disc IDB (port 13339); each offset names its base.
//
// THE LINES. sub_82976D48(R7, boxHash, lines*, f1 pad) is the one writer of a text box's content:
// it finds the records filed under the box's name in the TextBox registry R7 (sub_8218D820 at
// 0x82976D64), lays the lines into each (sub_829763F8 at 0x82976DA4: wrap with the guest's font,
// write each wrapped line through the text registry sub_827681B8, place the line elements with
// sub_82976790 -> sub_82876288 at 0x8297695C) and then frees the vector (0x82976DCC..0x82976DF4).
// The vector is `+4 begin, +8 end`, 16-byte entries `{+0 line name hash, +4 LHString, +8 bool}`
// (the free walk sub_824D1E50 steps 4 words and releases +4; sub_829763F8 sizes it `& ~15` at
// 0x82976434). It is read at ENTRY: an unfiled box (no R7 record) writes nothing, and the text
// is what the caller said, unwrapped. The TopBox's publisher sub_8217D7A0 passes the box
// `*dword_83598CD0` (0x8217DB40) and the lines TopTitle (`*disc dword_83558108`) and TopMain
// (`*disc dword_83558104`, 0x8217DAE4). `@Hud.Lines(box, n, hash1, text1, flag1, ...)`.
//
// THE TOPBOX QUEUE M = *(H+0x4C): post disc sub_824B5EE0(M, channel, Msg*, broadcast, player) — 42
// callers, e.g. Lua ShowTopBoxMessage disc 0x82521114 — refuses a message whose main text (Msg+8,
// kind vf0) is a tag the book does not hold (disc 0x824B5F3C) and pushes the rest into channel
// `*(M+76)[channel]` (+4 begin, +8 end of record pointers, record+0 the id). The Msg (ctor
// sub_824CF630) is +0 id, +4 title tag, +8 main text object (vtable, +4 its tag), +16 lifetime
// (float), +20 A label tag, +24 Y label tag, bytes +28 show A, +29 hold A, +31 show Y, +32 hold Y.
// A post that queued stores its record, sub_824CF6E0's 36-byte copy of the Msg (`bl sub_824CF6E0`
// 0x824D0F5C, null when the alloc failed, `li r3,0` 0x824D0F6C; disc `bl sub_824B48F0` 0x824B623C, `mr
// r3,r30` 0x824B6244), to its frame (`stw r3,var_C0` TU3 0x824D0F74; `stw r3,var_D0` disc 0x824B6250)
// and pushes it onto the back of the channel it names (TU3 `stw r3,0(r4)` 0x824D0FB4 / sub_826A32D8 at
// 0x824D0FC8; disc 0x824B6288 / sub_82CBDF18 at 0x824B629C); every refusal returns before that store
// (TU3 0x824D0E88 / 0x824D0ECC, disc 0x824B5F48 / 0x824B6218 to the tail 0x824B62B0), and the disc
// post returns no status. So `@TopBox.Post` is stated from the record that store hands
// (RefiiF3TopBoxRecord) during the post, and only then. Removal sub_824D0470(channel,
// id) — the per-channel erase every remover reaches (sub_824D1570 at 0x824D15B4) — returns 1 when it
// erased: `@TopBox.Remove(id)`. A timed message ends without it: the countdown sub_82272408 (disc
// sub_82273E68) frees the record (sub_824D0200 at 0x8227247C; disc sub_824B5410 at 0x82273EDC) and
// closes the gap itself: `@TopBox.Expire(id, main tag)`. Clear sub_824D14C0(M): `@TopBox.Clear`.
// Answer disc sub_824B70E0(M, answer 1 A / 4 Y): `@TopBox.Answer(answer)`. The current message is the back of the first
// non-empty channel (sub_82194538) — Godot's to work out from these.

#include <atomic>
#include <cstdint>
#include <string>

#include <rex/ppc.h>

#include "gui_statements.h"
#include "../../vfs/include/fable3_guest_build.h"

REX_EXTERN(__imp__rex_HudTextBox_SetLines);
REX_EXTERN(__imp__rex_TopBox_Post);
REX_EXTERN(__imp__rex_TopBox_RemoveFromChannel);
REX_EXTERN(__imp__rex_TopBox_ExpireRecord);
REX_EXTERN(__imp__rex_TopBox_Clear);
// Disc only: TU3 has no counterpart (its answers post through the generic sub_824D1BC0, stated by
// RefiiF3TopBoxAnswered and the replaced hold step), so the TU3 payload loads without it.
extern "C" __attribute__((weak)) REX_FUNC(__imp__rex_TopBox_Answer);

namespace {

using namespace refii::fable3;

const refii::guest::Addr kTopBoxNameHash{0x83598CD0u};
constexpr uint32_t kLinesBegin = 4u;
constexpr uint32_t kLinesEnd = 8u;
constexpr uint32_t kLineSize = 16u;
constexpr uint32_t kLineText = 4u;
constexpr uint32_t kLineFlag = 8u;
constexpr uint32_t kMostLines = 32u;

constexpr uint32_t kMsgId = 0u;
constexpr uint32_t kMsgTitle = 4u;
constexpr uint32_t kMsgMain = 8u;
constexpr uint32_t kMsgLifetime = 16u;
constexpr uint32_t kMsgLabelA = 20u;
constexpr uint32_t kMsgLabelY = 24u;
constexpr uint32_t kMsgShowA = 28u;
constexpr uint32_t kMsgHoldA = 29u;
constexpr uint32_t kMsgShowY = 31u;
constexpr uint32_t kMsgHoldY = 32u;

thread_local uint32_t t_laid_out_box = 0u;
thread_local bool t_post_queued = false;
/// The record the running post stored for its push (RefiiF3TopBoxRecord), 0 while it has stored none.
thread_local uint32_t t_pushed_record = 0u;

/// A record's main text tag (record+8, the text object; +4 its tag). A wide text (kind 4) is
/// queued with tag 0 whatever its Msg held (TU3 0x824CF8CC; disc 0x824B4ADC).
uint32_t MainTag(const uint8_t* base, uint32_t record) {
  const uint32_t main = LoadGuestU32(base, record + kMsgMain);
  return Plausible(main) ? LoadGuestU32(base, main + 4u) : 0u;
}

}  // namespace

uint32_t refii::fable3::LaidOutBox() { return t_laid_out_box; }

uint32_t refii::fable3::TopBoxName(const uint8_t* base) {
  return base != nullptr ? LoadGuestU32(base, kTopBoxNameHash) : 0u;
}

/// sub_82976D48(R7, box, lines, f1): the lines at entry; the box named for the position hook
/// while its layout runs.
REX_EXTERN(rex_HudTextBox_SetLines) {
  const uint32_t box = ctx.r4.u32;
  if (base != nullptr && Plausible(ctx.r5.u32)) {
    const uint32_t begin = LoadGuestU32(base, ctx.r5.u32 + kLinesBegin);
    const uint32_t end = LoadGuestU32(base, ctx.r5.u32 + kLinesEnd);
    if (Plausible(begin) && end >= begin && (end - begin) / kLineSize <= kMostLines) {
      Statement statement("@Hud.Lines");
      statement.Add(Text(Hex(box))).Add(Number(static_cast<float>((end - begin) / kLineSize)));
      for (uint32_t line = begin; line + kLineSize <= end; line += kLineSize) {
        statement.Add(Text(Hex(LoadGuestU32(base, line))))
            .Add(Text(ReadLhString(base, line + kLineText)))
            .Add(Boolean(base[line + kLineFlag] != 0u));
      }
      statement.Post();
    }
  }
  const uint32_t outer = t_laid_out_box;
  t_laid_out_box = box;
  __imp__rex_HudTextBox_SetLines(ctx, base);
  t_laid_out_box = outer;
}

namespace refii::fable3 {
/// Whether this thread's last post queued its message (it stored a record for its push): the one
/// answer on both builds, the disc post returning none.
bool TopBoxPostQueued() { return t_post_queued; }
}  // namespace refii::fable3

/// sub_824D0CC8(M, channel, msg, target): TU3 folds the disc's (…, broadcast, player) into one target
/// in r6 (`mr r29,r6` 0x824D0CE4; 1 and 2 are the disc's players, 0 also sends it to the network,
/// 3 is local only, 4 is never queued) and reads no r7; the disc's player is r7 (`mr r28,r7` disc
/// 0x824B5F00). Stated from the record it pushed.
REX_EXTERN(rex_TopBox_Post) {
  const uint32_t channel = ctx.r4.u32;
  const uint32_t player = refii::guest::Pick(ctx.r6.u32, ctx.r7.u32);
  const uint32_t outer = t_pushed_record;
  t_pushed_record = 0u;
  __imp__rex_TopBox_Post(ctx, base);
  const uint32_t record = t_pushed_record;
  t_pushed_record = outer;
  t_post_queued = base != nullptr && Plausible(record);
  if (!t_post_queued) {
    return;
  }
  const uint32_t main = LoadGuestU32(base, record + kMsgMain);
  Statement("@TopBox.Post")
      .Add(Text(Hex(LoadGuestU32(base, record + kMsgId))))
      .Add(Number(static_cast<float>(static_cast<int32_t>(channel))))
      .Add(Text(Hex(LoadGuestU32(base, record + kMsgTitle))))
      .Add(Text(Hex(Plausible(main) ? LoadGuestU32(base, main) : 0u)))
      .Add(Text(Hex(MainTag(base, record))))
      .Add(Number(LoadGuestF32(base, record + kMsgLifetime)))
      .Add(Text(Hex(LoadGuestU32(base, record + kMsgLabelA))))
      .Add(Text(Hex(LoadGuestU32(base, record + kMsgLabelY))))
      .Add(Boolean(base[record + kMsgShowA] != 0u))
      .Add(Boolean(base[record + kMsgHoldA] != 0u))
      .Add(Boolean(base[record + kMsgShowY] != 0u))
      .Add(Boolean(base[record + kMsgHoldY] != 0u))
      .Add(Number(static_cast<float>(static_cast<int32_t>(player))))
      .Post();
}

/// sub_824D0470(channel, id): `@TopBox.Remove(id)` when it erased.
REX_EXTERN(rex_TopBox_RemoveFromChannel) {
  const uint32_t id = ctx.r4.u32;
  __imp__rex_TopBox_RemoveFromChannel(ctx, base);
  if ((ctx.r3.u32 & 0xFFu) != 0u) {
    Statement("@TopBox.Remove").Add(Text(Hex(id))).Post();
  }
}

/// sub_824D0200(record), the record's free; its one caller is the countdown sub_82272408 at 0x8227247C
/// (disc sub_824B5410 from sub_82273E68 at 0x82273EDC), on a record whose lifetime ran out. Read
/// before the original frees +8 and the record: `@TopBox.Expire(id, main tag)`.
REX_EXTERN(rex_TopBox_ExpireRecord) {
  const uint32_t record = ctx.r3.u32;
  if (base != nullptr && Plausible(record)) {
    Statement("@TopBox.Expire")
        .Add(Text(Hex(LoadGuestU32(base, record + kMsgId))))
        .Add(Text(Hex(MainTag(base, record))))
        .Post();
  }
  __imp__rex_TopBox_ExpireRecord(ctx, base);
}

/// sub_824D14C0(M).
REX_EXTERN(rex_TopBox_Clear) {
  __imp__rex_TopBox_Clear(ctx, base);
  Statement("@TopBox.Clear").Post();
}

/// disc sub_824B70E0(M, answer), called by the hold and press answers (disc 0x824B6F4C, 0x824B70D0).
REX_EXTERN(rex_TopBox_Answer) {
  if (&__imp__rex_TopBox_Answer == nullptr) {
    return;
  }
  const uint32_t answer = ctx.r4.u32;
  Statement("@TopBox.Answer").Add(Number(static_cast<float>(static_cast<int32_t>(answer)))).Post();
  __imp__rex_TopBox_Answer(ctx, base);
}

/// TU3's press answer (sub_824D1B08), on its `bl sub_824D1BC0` (0x824D1BA0): r3 is the answer, which
/// sub_824D1BC0 posts as message 101. Not the function itself: the hold box and the button box answer
/// through it too. The hold's answer is stated by the replaced hold step (topbox_answer.cpp).
void RefiiF3TopBoxAnswered(PPCRegister& answer) {
  Statement("@TopBox.Answer").Add(Number(static_cast<float>(static_cast<int32_t>(answer.u32)))).Post();
}

/// The post's store of the record it pushes, `stw r3,var_C0(r1)` TU3 0x824D0F74 / `stw r3,var_D0(r1)` disc
/// 0x824B6250: r3, the record (0 when its alloc failed).
void RefiiF3TopBoxRecord(PPCRegister& record) { t_pushed_record = record.u32; }
