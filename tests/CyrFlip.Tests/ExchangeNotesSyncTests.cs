using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The sync engine of the quick notes on the exchange server (DEVICE-EXCHANGE 1.13, items FG to FM, ticket S0105,
    /// phase 2) between two real devices of one account over <see cref="FakeExchangeServer"/>: each device has its own
    /// entry, device key, notes and sync state, and every box is really sealed and opened - the server sees none of it.
    /// </summary>
    [Collection("ExchangeSecrets")]
    public class ExchangeNotesSyncTests : IDisposable
    {
        private readonly InMemorySecretStore _secrets = new InMemorySecretStore();
        private readonly FakeExchangeServer _server = new FakeExchangeServer();
        private readonly FakeAccount _alice;

        public ExchangeNotesSyncTests()
        {
            ExchangeSecrets.Use(_secrets);
            _alice = _server.AddAccount("alice");
            _server.Features.Add(ExchangeWire.FeatureNotes);
        }

        public void Dispose() => ExchangeSecrets.Use(null);

        // ---------------------------------------------------------------- create, edit, delete

        [Fact]
        public async Task ANoteCreatedOnThePcAppearsOnTheOtherDeviceAndAnEditThereComesBack()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote note = pc.Create("shopping\r\nmilk");

            Assert.True((await pc.Sync()).Ok);
            ExchangeNotesSyncReport got = await phone.Sync();
            Assert.True(got.Ok, got.Code);
            Assert.Equal(1, got.Received);
            QuickNote there = phone.Notes.Single();
            Assert.Equal(note.Id, there.Id);
            Assert.Equal("shopping\nmilk", there.RawText); // LF on the wire (item FH)
            Assert.Equal(note.CreatedAtUtc, there.CreatedAtUtc);

            phone.Edit(note.Id, "shopping\nmilk\nbread");
            Assert.Equal(1, (await phone.Sync()).Sent);
            ExchangeNotesSyncReport back = await pc.Sync();
            Assert.Equal(1, back.Received);
            Assert.Equal("shopping\nmilk\nbread", pc.Notes.Single().RawText);
            Assert.Equal(0, back.Conflicts);
        }

        [Fact]
        public async Task ABoxIsSealedForTheNotesDevicesAndTheServerHoldsNoClearText()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            FakeDevice clipboardOnly = _server.AddDevice(_alice, "watchDeviceId0000000A", "Watch");
            pc.Create("secret token 42");
            await pc.Sync();

            ExchangeNoteRecord stored = _alice.Notes.Single();
            Assert.DoesNotContain("secret", stored.BoxJson);
            List<string> to = ExchangeNotesSync.RecipientsOf(stored.BoxJson);
            Assert.Contains(pc.Entry.DeviceId, to);
            Assert.Contains(phone.Entry.DeviceId, to);
            Assert.DoesNotContain(clipboardOnly.DeviceId, to); // no role notes, never a recipient (item FI)
        }

        [Fact]
        public async Task ADeleteStaysDeletedAndAnOlderCopyNeverBringsItBack()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote note = pc.Create("to delete");
            await pc.Sync();
            await phone.Sync();

            phone.Delete(note.Id);
            Assert.Equal(1, (await phone.Sync()).Sent);
            ExchangeNotesSyncReport pcPass = await pc.Sync();
            Assert.Equal(1, pcPass.Deleted);
            Assert.Empty(pc.Notes);

            // an older copy (a state that still believes revision 1) is refused: the tombstone holds
            var stale = new ExchangeNotesSyncState { EntryId = pc.Entry.Id, NotesRevision = 1 };
            stale.Of(note.Id).Revision = 1;
            stale.Of(note.Id).Changed = true;
            var old = new ListNotes();
            old.AddLocal(note);
            ExchangeNotesSyncReport replay = await new ExchangeNotesSync(Client(), () => { }).SyncAsync(pc.Entry, old, stale, CancellationToken.None);
            Assert.True(replay.Ok, replay.Code);
            Assert.True(_alice.Notes.Single(r => r.NoteId == ExchangeNotes.NoteIdOf(note.Id)).Deleted);
            Assert.DoesNotContain(old.Snapshot(), n => n.Id == note.Id);
        }

        // ---------------------------------------------------------------- item FJ, each branch

        [Fact]
        public async Task AnEditAgainstATombstoneSurvivesAsANewNote()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote note = pc.Create("draft");
            await pc.Sync();
            await phone.Sync();
            phone.Delete(note.Id);
            await phone.Sync();

            pc.Edit(note.Id, "draft, edited offline");
            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.Equal(1, pass.Conflicts);
            QuickNote survivor = pc.Notes.Single();
            Assert.NotEqual(note.Id, survivor.Id);
            Assert.Equal("draft, edited offline", survivor.RawText);
            Assert.True(_alice.Notes.Single(r => r.NoteId == ExchangeNotes.NoteIdOf(note.Id)).Deleted);
            Assert.Contains(_alice.Notes, r => r.NoteId == ExchangeNotes.NoteIdOf(survivor.Id) && !r.Deleted);

            await phone.Sync();
            Assert.Equal("draft, edited offline", phone.Notes.Single().RawText);
        }

        [Fact]
        public async Task TwoEditsKeepBothTheStoredVersionUnderItsIdAndTheLocalOneUnderTheDeviceName()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote note = pc.Create("v1", "Plan");
            await pc.Sync();
            await phone.Sync();

            phone.Edit(note.Id, "v2 from the phone");
            await phone.Sync();
            pc.Edit(note.Id, "v2 from the pc");
            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.Equal(1, pass.Conflicts);

            Assert.Equal("v2 from the phone", pc.Notes.Single(n => n.Id == note.Id).RawText);
            QuickNote copy = pc.Notes.Single(n => n.Id != note.Id);
            Assert.Equal("v2 from the pc", copy.RawText);
            Assert.Equal("Plan (PC)", copy.Title);

            await phone.Sync();
            Assert.Equal(2, phone.Notes.Count);
            Assert.Contains(phone.Notes, n => n.RawText == "v2 from the pc");
        }

        [Fact]
        public async Task ALocalDeleteLosesToALiveEditAndTheNoteStays()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote note = pc.Create("keep me");
            await pc.Sync();
            await phone.Sync();

            phone.Edit(note.Id, "keep me, edited");
            await phone.Sync();
            pc.Delete(note.Id);
            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.Equal(1, pass.Conflicts);
            Assert.Equal("keep me, edited", pc.Notes.Single().RawText);
            Assert.False(_alice.Notes.Single().Deleted);
        }

        [Fact]
        public async Task ALocalDeleteInTheSameSessionLosesToARemoteEditAndConverges()
        {
            // CYRFLP-0609 (FMSWIN-1260 F10-02): uses real QuickNotesService + QuickNotesSyncLocal + ExchangeNotesSyncLedger
            // so _deletedIds stays populated in the same session while the remote edit beats the offline delete.
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cyrflip-0609-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);
            string journal = System.IO.Path.Combine(folder, QuickNotesStore.FileName);
            string statePath = System.IO.Path.Combine(folder, ExchangeNotesSyncStore.FileName);
            try
            {
                Device pcIdentity = await Join("PC"), phone = await Join("Phone");
                var sync = new ExchangeNotesSync(Client(), () => { },
                    () => new DateTime(2026, 12, 27, 18, 42, 0, DateTimeKind.Utc));
                var ledger = ExchangeNotesSyncLedger.Load(statePath, work => work());

                SynchronizationContext? previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(null);
                QuickNotesService service;
                try { service = new QuickNotesService(new QuickNotesStore(journal, new TestNotesCipher()), loadNow: true); }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }

                Guid n3Id;
                long remoteRev;
                using (service)
                using (QuickNotesSyncLocal.Bind(service, ledger))
                {
                    var local = new QuickNotesSyncLocal(service, ledger, owner: null);
                    QuickNote n3 = service.CreateDraft(QuickNoteKind.Text);
                    n3.RawText = "FMSWIN1260-N3";
                    Assert.True(service.Commit(n3));
                    n3Id = n3.Id;

                    ExchangeNotesSyncReport seedPc = (await ledger.RunPassAsync(sync, pcIdentity.Entry, local, CancellationToken.None))!;
                    Assert.True(seedPc.Ok, seedPc.Code);
                    Assert.True((await phone.Sync()).Ok);

                    // Offline on phone: edit N3 and push first.
                    phone.Edit(n3Id, "FMSWIN1260-N3 PHONE-ADD-N3");
                    Assert.Equal(1, (await phone.Sync()).Sent);
                    remoteRev = _alice.Notes.Single(r => r.NoteId == ExchangeNotes.NoteIdOf(n3Id)).Revision;

                    // Offline on PC in the same session: delete N3.
                    service.Delete(service.Find(n3Id)!);
                    Assert.Null(service.Find(n3Id));
                    Assert.True(service.IsDeleted(n3Id));
                    Assert.True(ledger.State.Notes[n3Id].DeletedLocally);

                    // Reconnect PC and sync: note-conflict with live record must restore N3.
                    ExchangeNotesSyncReport pass = (await ledger.RunPassAsync(sync, pcIdentity.Entry, local, CancellationToken.None))!;
                    Assert.True(pass.Ok, pass.Code);
                    Assert.Equal(1, pass.Conflicts);
                    Assert.Equal(1, pass.Received);

                    QuickNote restored = Assert.Single(service.Notes);
                    Assert.Equal(n3Id, restored.Id);
                    Assert.Equal("FMSWIN1260-N3 PHONE-ADD-N3", restored.RawText);
                    Assert.False(service.IsDeleted(n3Id));

                    ExchangeNoteSyncState state = ledger.State.Notes[n3Id];
                    Assert.Equal(remoteRev, state.Revision);
                    Assert.False(state.Changed);
                    Assert.False(state.DeletedLocally);
                    Assert.False(_alice.Notes.Single(r => r.NoteId == ExchangeNotes.NoteIdOf(n3Id)).Deleted);

                    ExchangeNotesSyncState persisted = ExchangeNotesSyncStore.Load(statePath);
                    Assert.Equal(remoteRev, persisted.Notes[n3Id].Revision);
                    Assert.False(persisted.Notes[n3Id].Changed);
                    Assert.False(persisted.Notes[n3Id].DeletedLocally);

                    // Editing the restored note later in the same session commits and syncs cleanly.
                    restored.RawText = "FMSWIN1260-N3 PHONE-ADD-N3 PC-FOLLOWUP";
                    service.Touch(restored);
                    Assert.True(service.Commit(restored));
                    ExchangeNotesSyncReport followUp = (await ledger.RunPassAsync(sync, pcIdentity.Entry, local, CancellationToken.None))!;
                    Assert.True(followUp.Ok, followUp.Code);
                    Assert.Equal(1, followUp.Sent);
                    Assert.True((await phone.Sync()).Ok);
                    Assert.Equal("FMSWIN1260-N3 PHONE-ADD-N3 PC-FOLLOWUP", phone.Notes.Single(n => n.Id == n3Id).RawText);
                }

                // Reopening the journal preserves the restored note and its follow-up edit.
                previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(null);
                QuickNotesService reopened;
                try { reopened = new QuickNotesService(new QuickNotesStore(journal, new TestNotesCipher()), loadNow: true); }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
                using (reopened)
                    Assert.Equal("FMSWIN1260-N3 PHONE-ADD-N3 PC-FOLLOWUP", Assert.Single(reopened.Notes).RawText);
            }
            finally
            {
                try { System.IO.Directory.Delete(folder, true); } catch { }
            }
        }

        private sealed class TestNotesCipher : IQuickNotesCipher
        {
            public string Protect(string plain) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plain));
            public string? Unprotect(string cipher)
            {
                try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cipher)); }
                catch { return null; }
            }
        }

        [Fact]
        public async Task AnUnchangedLocalNoteTakesTheStoredRecordAndSendsNothing()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote note = pc.Create("a");
            await pc.Sync();
            await phone.Sync();
            phone.Edit(note.Id, "b");
            await phone.Sync();

            int puts = _server.Seen.Count(t => t == "notes_put");
            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.Equal(1, pass.Received);
            Assert.Equal(0, pass.Sent);
            Assert.Equal(puts, _server.Seen.Count(t => t == "notes_put"));
        }

        [Fact]
        public async Task ANoteCreatedBeforeTheSecondDeviceJoinedIsResealedForIt()
        {
            Device pc = await Join("PC");
            QuickNote note = pc.Create("early");
            await pc.Sync();
            Device phone = await Join("Phone");

            ExchangeNotesSyncReport reseal = await pc.Sync();
            Assert.True(reseal.Ok, reseal.Code);
            Assert.Equal(0, reseal.Sent); // the same content, a new box (item FJ, resealing)
            Assert.Contains(phone.Entry.DeviceId, ExchangeNotesSync.RecipientsOf(_alice.Notes.Single().BoxJson));

            await phone.Sync();
            Assert.Equal("early", phone.Notes.Single(n => n.Id == note.Id).RawText);
        }

        // ---------------------------------------------------------------- listing: more and full

        [Fact]
        public async Task PagingWithMoreReadsEveryRecord()
        {
            _alice.NotesPageSize = 2;
            Device pc = await Join("PC"), phone = await Join("Phone");
            for (int i = 0; i < 5; i++) pc.Create("note " + i);
            await pc.Sync();

            ExchangeNotesSyncReport got = await phone.Sync();
            Assert.Equal(5, got.Received);
            Assert.Equal(5, phone.Notes.Count);
            Assert.Equal(5, phone.State.NotesRevision);
        }

        [Fact]
        public async Task AFullAnswerAfterAPurgeDeletesWhatTheServerNoLongerHolds()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote gone = pc.Create("gone");
            QuickNote stays = pc.Create("stays");
            await pc.Sync();
            await phone.Sync();
            phone.Delete(gone.Id);
            await phone.Sync();
            phone.Create("third"); // raises the revision above the purged tombstone
            await phone.Sync();
            _alice.PurgeTombstones();
            Assert.True(_alice.NotesHorizon > pc.State.NotesRevision);

            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.DoesNotContain(pc.Notes, n => n.Id == gone.Id);
            Assert.Contains(pc.Notes, n => n.Id == stays.Id);
            Assert.Equal(2, pc.Notes.Count);
        }

        [Fact]
        public async Task APagedFullListingAfterPurgeSendsFullTrueAndDeletesOnlyAfterTheLastPage()
        {
            // Item FW / Item GB notes-paging-full-after-purge:
            // three ~150 KiB live notes at revisions 3, 4, 5 (one per 262144-byte frame), tombstones purged up to
            // notesHorizon 9 (above every live revision), client starts with since = 4 and holds a 4th purged note.
            Device pc = await Join("PC"), phone = await Join("Phone");
            string bigBody = new string('L', 110000); // ~150 KiB sealed box -> 1 record per 262144-byte frame
            QuickNote purged1 = pc.Create("gone-1");
            QuickNote purged2 = pc.Create("gone-2");
            QuickNote live3 = pc.Create(bigBody + "-3");
            QuickNote live4 = pc.Create(bigBody + "-4");
            QuickNote live5 = pc.Create(bigBody + "-5");
            await pc.Sync();
            await phone.Sync();

            // Phone deletes purged1 (rev 6) and purged2 (rev 7) and creates+deletes a temp note (revs 8, 9) so horizon becomes 9.
            phone.Delete(purged1.Id);
            phone.Delete(purged2.Id);
            await phone.Sync();
            QuickNote temp = phone.Create("temp");
            await phone.Sync();
            phone.Delete(temp.Id);
            await phone.Sync();
            _alice.PurgeTombstones();
            Assert.Equal(9, _alice.NotesHorizon);
            Assert.Equal(3, _alice.Notes.Count);
            Assert.All(_alice.Notes, r => Assert.True(r.Revision < _alice.NotesHorizon));

            // Simulate PC having synced through revision 4 (still holding purged1, purged2, live3, live4; missing live5).
            pc.State.NotesRevision = 4;
            pc.Notes.RemoveAll(n => n.Id == live5.Id);
            pc.State.Notes.Remove(live5.Id);
            _server.NotesListRequests.Clear();

            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.Equal(9, pc.State.NotesRevision);
            Assert.Equal(3, pc.Notes.Count);
            Assert.DoesNotContain(pc.Notes, n => n.Id == purged1.Id || n.Id == purged2.Id);
            Assert.Contains(pc.Notes, n => n.Id == live3.Id);
            Assert.Contains(pc.Notes, n => n.Id == live4.Id);
            Assert.Contains(pc.Notes, n => n.Id == live5.Id);

            // First request omits full (since = 4); continuations send full: true with since = 3, then since = 4.
            Assert.Equal(3, _server.NotesListRequests.Count);
            Assert.Equal(4, _server.NotesListRequests[0].Long("since"));
            Assert.False(_server.NotesListRequests[0].Has("full"));
            Assert.Equal(3, _server.NotesListRequests[1].Long("since"));
            Assert.True(_server.NotesListRequests[1].Bool("full"));
            Assert.Equal(4, _server.NotesListRequests[2].Long("since"));
            Assert.True(_server.NotesListRequests[2].Bool("full"));
        }

        [Fact]
        public async Task ADisconnectMidFullListingDeletesNothingAndRestartsWithFullAbsent()
        {
            // Item FW: a full listing cut off by a disconnect applies no deletions and restarts with full absent.
            _alice.NotesPageSize = 1;
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote gone = pc.Create("gone");
            QuickNote live1 = pc.Create("live-1");
            QuickNote live2 = pc.Create("live-2");
            await pc.Sync();
            await phone.Sync();
            phone.Delete(gone.Id);
            await phone.Sync();
            _alice.PurgeTombstones();

            _server.NotesListRequests.Clear();
            _server.DropNotesListOnCall = 2; // page 1 succeeds (more: true), page 2 drops
            long beforeRev = pc.State.NotesRevision;

            ExchangeNotesSyncReport cut = await pc.Sync();
            Assert.False(cut.Ok);
            Assert.Equal(beforeRev, pc.State.NotesRevision);
            Assert.Equal(3, pc.Notes.Count); // nothing deleted before more: false
            Assert.Contains(pc.Notes, n => n.Id == gone.Id);
            Assert.Contains(pc.Notes, n => n.Id == live2.Id);

            // Next pass starts again with full absent and finishes cleanly.
            _server.NotesListRequests.Clear();
            ExchangeNotesSyncReport retry = await pc.Sync();
            Assert.True(retry.Ok, retry.Code);
            Assert.False(_server.NotesListRequests[0].Has("full"));
            Assert.True(_server.NotesListRequests[1].Bool("full"));
            Assert.Equal(2, pc.Notes.Count);
            Assert.DoesNotContain(pc.Notes, n => n.Id == gone.Id);
            Assert.Contains(pc.Notes, n => n.Id == live1.Id);
            Assert.Contains(pc.Notes, n => n.Id == live2.Id);
        }

        [Fact]
        public async Task AStalledMoreTruePageNeverRunsTheDeletionRuleOrAdvancesRevision()
        {
            // Item FW: a misbehaving server returning more: true without advancing must not trigger deletions.
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote n1 = pc.Create("one");
            QuickNote n2 = pc.Create("two");
            await pc.Sync();
            await phone.Sync();
            long beforeRev = pc.State.NotesRevision;

            _server.OverrideNotesList = _ => new ExchangeMembers("notes_changes")
                .Add("notesRevision", 99L).Add("notesHorizon", 99L)
                .Add("records", new object[0]).Add("more", true).Add("full", true);

            ExchangeNotesSyncReport stalled = await pc.Sync();
            Assert.Equal(ExchangeCodes.Unanswered, stalled.Code);
            Assert.Equal(beforeRev, pc.State.NotesRevision);
            Assert.Equal(2, pc.Notes.Count);
            Assert.Contains(pc.Notes, n => n.Id == n1.Id);
            Assert.Contains(pc.Notes, n => n.Id == n2.Id);
        }

        [Fact]
        public async Task ANoteConflictWithoutCurrentAppliesTombstoneRulesForEditResealAndDelete()
        {
            // Item FX: note-conflict without current (purged on server) -> edit survives as new, reseal deletes locally, delete finishes.
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote editedNote = pc.Create("edited-original");
            QuickNote resealNote = pc.Create("reseal-original");
            QuickNote deletedNote = pc.Create("delete-original");
            await pc.Sync();
            await phone.Sync();

            // Simulate server purging all three records while PC still holds their old revisions,
            // and keep PC's NotesRevision at the server's so PullAsync returns empty and PushAsync meets note-conflict without current.
            _alice.Notes.Clear();
            pc.State.NotesRevision = _alice.NotesRevision;

            // 1. Edited local note survives under a new noteId.
            pc.Edit(editedNote.Id, "edited-offline");
            // 2. Unedited local note triggers a reseal (force missing recipient).
            pc.State.Notes[resealNote.Id].Recipients.Clear();
            // 3. Local delete finishes cleanly.
            pc.Delete(deletedNote.Id);

            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.Equal(1, pass.Conflicts);
            Assert.Equal(1, pass.Deleted);
            Assert.DoesNotContain(pc.Notes, n => n.Id == editedNote.Id);
            Assert.DoesNotContain(pc.Notes, n => n.Id == resealNote.Id);
            Assert.DoesNotContain(pc.Notes, n => n.Id == deletedNote.Id);
            Assert.False(pc.State.Notes.ContainsKey(deletedNote.Id));
            QuickNote survivor = Assert.Single(pc.Notes);
            Assert.NotEqual(editedNote.Id, survivor.Id);
            Assert.Equal("edited-offline", survivor.RawText);
            Assert.Contains(_alice.Notes, r => r.NoteId == ExchangeNotes.NoteIdOf(survivor.Id) && !r.Deleted);
        }

        [Fact]
        public async Task CapacityOnPutMarksNoteTooLargeAndNeverResendsUntilEdited()
        {
            // Item FX: capacity refusal leaves note local, reports TooLarge, continues pass, and never resends same box until edited.
            Device pc = await Join("PC");
            QuickNote small = pc.Create("ok");
            QuickNote big = pc.Create(new string('B', 4000));
            _alice.MaxNotesChangesFrameBytes = 3000; // small fits, big triggers capacity

            ExchangeNotesSyncReport first = await pc.Sync();
            Assert.True(first.Ok, first.Code);
            Assert.Equal(1, first.Sent);
            Assert.Equal(1, first.TooLarge);
            Assert.True(pc.State.Notes[big.Id].TooLarge);
            Assert.Single(_alice.Notes, r => r.NoteId == ExchangeNotes.NoteIdOf(small.Id));

            // Second sync without editing big: zero notes_put sent, still reported as TooLarge.
            int putsBefore = _server.Seen.Count(t => t == "notes_put");
            ExchangeNotesSyncReport second = await pc.Sync();
            Assert.True(second.Ok, second.Code);
            Assert.Equal(putsBefore, _server.Seen.Count(t => t == "notes_put"));
            Assert.Equal(1, second.TooLarge);

            // Editing big to a short body clears TooLarge and syncs cleanly.
            pc.Edit(big.Id, "now short");
            ExchangeNotesSyncReport third = await pc.Sync();
            Assert.True(third.Ok, third.Code);
            Assert.Equal(1, third.Sent);
            Assert.Equal(0, third.TooLarge);
            Assert.False(pc.State.Notes[big.Id].TooLarge);
            Assert.Equal(2, _alice.Notes.Count);
        }

        [Fact]
        public async Task ByteLimitSetsLimitReachedOnGrowingEditWhileDeletesAndShrinkingEditsSucceed()
        {
            // Item FZ: raising edit sets LimitReached; non-raising edit and delete succeed; delete frees bytes for create in same pass.
            Device pc = await Join("PC");
            QuickNote a = pc.Create(new string('a', 1500));
            QuickNote b = pc.Create(new string('b', 1500));
            Assert.True((await pc.Sync()).Ok);

            // Cap bytes at current stored total: growing edit on 'a' must be refused limit-reached, while shrinking 'b' succeeds.
            _alice.NotesBytes = _alice.LiveNotesBytes();
            pc.Edit(a.Id, new string('A', 4000));
            ExchangeNotesSyncReport grow = await pc.Sync();
            Assert.True(grow.Ok, grow.Code);
            Assert.True(grow.LimitReached);
            Assert.Equal(0, grow.Sent);
            Assert.True(pc.State.Notes[a.Id].Changed);

            // Shrinking edit on 'b' is exempt from FZ and succeeds even while 'a' still exceeds the byte limit.
            pc.Edit(b.Id, new string('b', 300));
            ExchangeNotesSyncReport shrink = await pc.Sync();
            Assert.True(shrink.Ok, shrink.Code);
            Assert.True(shrink.LimitReached); // 'a' still refused
            Assert.Equal(1, shrink.Sent);     // 'b' succeeded

            // Deleting 'b' runs before creates, freeing bytes so a fitting new note succeeds in the same pass.
            pc.Edit(a.Id, new string('a', 1500)); // restore 'a' to fit
            Assert.True((await pc.Sync()).Ok);
            _alice.NotesBytes = _alice.LiveNotesBytes();
            pc.Delete(b.Id);
            QuickNote c = pc.Create("fits");
            ExchangeNotesSyncReport freed = await pc.Sync();
            Assert.True(freed.Ok, freed.Code);
            Assert.False(freed.LimitReached);
            Assert.Equal(2, freed.Sent);
            Assert.Contains(_alice.Notes, r => r.NoteId == ExchangeNotes.NoteIdOf(c.Id) && !r.Deleted);

            // Under FZ, a smaller new note still succeeds after a larger new note hits limit-reached.
            _alice.NotesBytes = _alice.LiveNotesBytes() + 600;
            QuickNote huge = pc.Create(new string('H', 1500));
            QuickNote tiny = pc.Create("ok");
            ExchangeNotesSyncReport mixed = await pc.Sync();
            Assert.True(mixed.Ok, mixed.Code);
            Assert.True(mixed.LimitReached);
            Assert.Equal(1, mixed.Sent);
            Assert.DoesNotContain(_alice.Notes, r => r.NoteId == ExchangeNotes.NoteIdOf(huge.Id));
            Assert.Contains(_alice.Notes, r => r.NoteId == ExchangeNotes.NoteIdOf(tiny.Id) && !r.Deleted);
        }

        // ---------------------------------------------------------------- limits and refusals

        [Fact]
        public async Task ANoteAboveTheLimitStaysOnThisDeviceAndOneAtTheLimitTravels()
        {
            Device pc = await Join("PC"), phone = await Join("Phone");
            QuickNote probe = pc.Create("");
            int overhead = ExchangeNotePayload.Encode(probe).Length;
            pc.Notes.Clear();
            pc.Create(new string('x', ExchangeNotes.MaxPayloadBytes - overhead));
            pc.Create(new string('y', ExchangeNotes.MaxPayloadBytes - overhead + 1));

            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.Equal(1, pass.Sent);
            Assert.Equal(1, pass.TooLarge);
            await phone.Sync();
            Assert.Single(phone.Notes);
        }

        [Fact]
        public async Task ANewNoteAboveTheAccountCountStaysLocalAndSaysSo()
        {
            _alice.NotesCount = 1;
            Device pc = await Join("PC");
            pc.Create("one");
            pc.Create("two");
            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.True(pass.LimitReached);
            Assert.Equal(1, pass.Sent);
        }

        [Fact]
        public async Task AServerWithoutSealedGetsNothingNoClearFallback()
        {
            Device pc = await Join("PC");
            pc.Create("x");
            _server.Features.Remove(ExchangeWire.FeatureSealed);
            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.Equal(ExchangeCodes.ServerNoE2e, pass.Code);
            Assert.DoesNotContain(_server.Seen, t => t.StartsWith("notes_", StringComparison.Ordinal));
            Assert.Empty(_alice.Notes);
        }

        [Fact]
        public async Task AServerWithoutTheNotesFeatureIsNeverSentANotesFrame()
        {
            _server.Features.Remove(ExchangeWire.FeatureNotes);
            Device pc = await Join("PC");
            pc.Create("x");
            Assert.Equal(ExchangeNotesSync.ReasonServerNoNotes, (await pc.Sync()).Code);
            Assert.DoesNotContain(_server.Seen, t => t.StartsWith("notes_", StringComparison.Ordinal));
        }

        [Fact]
        public async Task AGuestAccountIsRefusedNotPermitted()
        {
            Device pc = await Join("PC");
            _alice.Kind = "guest";
            Assert.Equal(ExchangeCodes.NotPermitted, (await pc.Sync()).Code);
            Assert.DoesNotContain(_server.Seen, t => t.StartsWith("notes_", StringComparison.Ordinal));
        }

        [Fact]
        public async Task AnEntryEnrolledWithoutTheNotesRoleAsksToSignInAgain()
        {
            Device pc = await Join("PC");
            _alice.Devices.Single(d => d.DeviceId == pc.Entry.DeviceId).Roles = new List<string> { "clipboard" };
            pc.Create("x");
            Assert.Equal(ExchangeNotesSync.ReasonRoleMissing, (await pc.Sync()).Code);
            Assert.DoesNotContain(_server.Seen, t => t.StartsWith("notes_", StringComparison.Ordinal));
        }

        [Fact]
        public async Task ANoteWhoseFirstAnswerWasLostIsNotDuplicated()
        {
            Device pc = await Join("PC");
            QuickNote note = pc.Create("once");
            await pc.Sync();
            // the state forgets the stored revision, as after a put whose answer never arrived
            pc.State.Notes.Clear();
            pc.State.NotesRevision = 0;

            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.Single(pc.Notes);
            Assert.Single(_alice.Notes);
            Assert.Equal(1, pc.State.Notes[note.Id].Revision);
        }

        [Fact]
        public async Task APreJoinUnreadableServerRecordWithSameLocalNoteIsNotDuplicatedOrUploaded()
        {
            Device oldPc = await Join("OldPc");
            QuickNote note = oldPc.Create("pre-join body", "PreJoin");
            Assert.True((await oldPc.Sync()).Ok);
            _alice.Devices.RemoveAll(d => d.DeviceId == oldPc.Entry.DeviceId);

            Device staging = await Join("STAGING");
            staging.Notes.Add(note.Clone());
            int putsBefore = _server.Seen.Count(t => t == "notes_put");

            ExchangeNotesSyncReport first = await staging.Sync();
            Assert.True(first.Ok, first.Code);
            Assert.Equal(1, first.Unreadable);
            Assert.Equal(0, first.Conflicts);
            Assert.Equal(0, first.Sent);
            Assert.Equal(putsBefore, _server.Seen.Count(t => t == "notes_put"));
            Assert.Single(_alice.Notes);
            Assert.Equal(1, _alice.Notes[0].Revision);
            QuickNote kept = Assert.Single(staging.Notes);
            Assert.Equal(note.Id, kept.Id);
            Assert.Equal("PreJoin", kept.Title);
            Assert.Equal("pre-join body", kept.RawText);
            Assert.True(staging.State.Notes[note.Id].Unreadable);
            Assert.Equal(1, staging.State.Notes[note.Id].Revision);
            Assert.False(staging.State.Notes[note.Id].Changed);

            // Editing the held note locally still keeps it local without duplicating on the server.
            staging.Edit(note.Id, "edited locally");
            ExchangeNotesSyncReport second = await staging.Sync();
            Assert.True(second.Ok, second.Code);
            Assert.Equal(1, second.Unreadable);
            Assert.Equal(0, second.Conflicts);
            Assert.Equal(0, second.Sent);
            Assert.Equal(putsBefore, _server.Seen.Count(t => t == "notes_put"));
            Assert.Single(_alice.Notes);
            Assert.Equal("edited locally", staging.Notes.Single().RawText);

            // A full listing after purge neither deletes the local copy nor uploads it silently.
            _alice.Notes.Clear();
            _alice.NotesHorizon = _alice.NotesRevision + 1;
            ExchangeNotesSyncReport afterPurge = await staging.Sync();
            Assert.True(afterPurge.Ok, afterPurge.Code);
            Assert.Equal(1, afterPurge.Unreadable);
            Assert.Equal(0, afterPurge.Deleted);
            Assert.Equal(0, afterPurge.Sent);
            Assert.Empty(_alice.Notes);
            Assert.Equal("edited locally", Assert.Single(staging.Notes).RawText);
        }

        [Fact]
        public async Task AnUnreadableConflictDuringPushDoesNotDeleteOrDuplicateTheLocalNote()
        {
            Device phone = await Join("Phone"), pc = await Join("PC");
            QuickNote note = pc.Create("v1", "Shared");
            await pc.Sync();
            await phone.Sync();

            FakeDevice pcDevice = _alice.Devices.Single(d => d.DeviceId == pc.Entry.DeviceId);
            pcDevice.Roles = new List<string> { "clipboard" };
            phone.Edit(note.Id, "v2 phone only");
            Assert.Equal(1, (await phone.Sync()).Sent);
            pcDevice.Roles = new List<string> { "clipboard", ExchangeWire.RoleNotes };

            pc.Edit(note.Id, "v2 pc local");
            ExchangeNotesSyncReport pass = await pc.Sync();
            Assert.True(pass.Ok, pass.Code);
            Assert.Equal(0, pass.Conflicts);
            Assert.Equal(1, pass.Unreadable);
            Assert.Equal(0, pass.Sent);
            Assert.Single(_alice.Notes);
            Assert.Equal(2, _alice.Notes[0].Revision);
            QuickNote kept = Assert.Single(pc.Notes);
            Assert.Equal(note.Id, kept.Id);
            Assert.Equal("Shared", kept.Title);
            Assert.Equal("v2 pc local", kept.RawText);
            Assert.True(pc.State.Notes[note.Id].Unreadable);
            Assert.True(pc.State.Notes[note.Id].Changed);
        }

        [Fact]
        public async Task AReadableResealAfterUnreadableAdoptsSameContentWithoutDuplicating()
        {
            Device oldPc = await Join("OldPc"), helper = await Join("Helper");
            QuickNote note = oldPc.Create("same text", "Same");
            await oldPc.Sync();
            await helper.Sync();

            Device staging = await Join("STAGING");
            staging.Notes.Add(note.Clone());
            ExchangeNotesSyncReport held = await staging.Sync();
            Assert.True(held.Ok, held.Code);
            Assert.Equal(1, held.Unreadable);
            Assert.True(staging.State.Notes[note.Id].Unreadable);

            Assert.True((await helper.Sync()).Ok); // reseals the same content to include STAGING
            ExchangeNotesSyncReport adopted = await staging.Sync();
            Assert.True(adopted.Ok, adopted.Code);
            Assert.Equal(0, adopted.Unreadable);
            Assert.Equal(0, adopted.Conflicts);
            Assert.Equal(0, adopted.Sent);
            Assert.Single(staging.Notes);
            Assert.Single(_alice.Notes);
            Assert.False(staging.State.Notes[note.Id].Unreadable);
            Assert.Equal(_alice.Notes[0].Revision, staging.State.Notes[note.Id].Revision);
        }

        [Fact]
        public async Task AReadableDivergentVersionAfterUnreadableResolvesWithoutDeadlock()
        {
            Device oldPc = await Join("OldPc"), helper = await Join("Helper");
            QuickNote note = oldPc.Create("initial", "Plan");
            await oldPc.Sync();
            await helper.Sync();

            Device staging = await Join("STAGING");
            staging.Notes.Add(note.Clone());
            Assert.Equal(1, (await staging.Sync()).Unreadable);

            staging.Edit(note.Id, "staging edit");
            helper.Edit(note.Id, "helper edit");
            Assert.Equal(1, (await helper.Sync()).Sent);

            ExchangeNotesSyncReport resolved = await staging.Sync();
            Assert.True(resolved.Ok, resolved.Code);
            Assert.Equal(0, resolved.Unreadable);
            Assert.Equal(1, resolved.Conflicts);
            Assert.Equal(2, staging.Notes.Count);
            Assert.Equal("helper edit", staging.Notes.Single(n => n.Id == note.Id).RawText);
            Assert.Contains(staging.Notes, n => n.Id != note.Id && n.RawText == "staging edit");
            Assert.False(staging.State.Notes[note.Id].Unreadable);
        }

        [Fact]
        public void ARecipientListOfABoxThatDoesNotReadIsEmpty()
        {
            Assert.Empty(ExchangeNotesSync.RecipientsOf(""));
            Assert.Empty(ExchangeNotesSync.RecipientsOf("{not json"));
            Assert.Equal(new[] { "a", "b" }, ExchangeNotesSync.RecipientsOf("{\"from\":\"a\",\"keys\":[{\"to\":\"b\"},{\"to\":\"a\"}]}"));
        }

        // ---------------------------------------------------------------- the state file (phase 3, assumption A2)

        [Fact]
        public void TheStateFileRoundTripsAndHoldsNoNoteText()
        {
            var state = new ExchangeNotesSyncState { EntryId = "entry1", NotesRevision = 42 };
            Guid a = Guid.NewGuid(), b = Guid.NewGuid();
            state.Of(a).Revision = 7;
            state.Of(a).Changed = true;
            state.Of(a).Recipients.AddRange(new[] { "pc", "phone" });
            state.Of(b).Revision = 9;
            state.Of(b).DeletedLocally = true;
            state.Of(Guid.NewGuid()).TooLarge = true;
            Guid unreadableId = Guid.NewGuid();
            state.Of(unreadableId).Unreadable = true;

            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cyrflip-s0105-" + Guid.NewGuid().ToString("N"));
            string path = System.IO.Path.Combine(folder, ExchangeNotesSyncStore.FileName);
            try
            {
                Assert.True(ExchangeNotesSyncStore.Save(path, state));
                Assert.True(ExchangeNotesSyncStore.Save(path, state)); // over an existing file
                ExchangeNotesSyncState back = ExchangeNotesSyncStore.Load(path);
                Assert.Equal("entry1", back.EntryId);
                Assert.Equal(42, back.NotesRevision);
                Assert.Equal(4, back.Notes.Count);
                Assert.True(back.Notes[a].Changed);
                Assert.Equal(new[] { "pc", "phone" }, back.Notes[a].Recipients);
                Assert.True(back.Notes[b].DeletedLocally);
                Assert.True(back.Notes[unreadableId].Unreadable);
                Assert.False(System.IO.File.Exists(path + ".tmp"));
            }
            finally { System.IO.Directory.Delete(folder, true); }
        }

        [Fact]
        public void AStateFileThatDoesNotReadIsAnEmptyStateBoundToNoEntry()
        {
            Assert.Null(ExchangeNotesSyncStore.Parse("{not json"));
            Assert.Null(ExchangeNotesSyncStore.Parse("{\"v\":2,\"notes\":[]}"));
            ExchangeNotesSyncState partial = ExchangeNotesSyncStore.Parse(
                "{\"v\":1,\"entryId\":\"e\",\"notesRevision\":-5,\"notes\":[{\"id\":\"NOT-A-UUID\",\"rev\":1},{\"id\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"rev\":3}]}")!;
            Assert.Equal(0, partial.NotesRevision);
            Assert.Single(partial.Notes);
            Assert.Equal("", ExchangeNotesSyncStore.Load(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json")).EntryId);
        }

        [Fact]
        public void TheStateFileNeverEntersASupportBundle()
            => Assert.Contains(ExchangeNotesSyncStore.FileName, SupportBundle.ExcludedFiles);

        // ---------------------------------------------------------------- helpers

        private ExchangeClient Client() => new ExchangeClient(_server, "26.11.15.1200");

        private async Task<Device> Join(string name)
        {
            ExchangeOutcome<ExchangeAccountEntry> joined = await ExchangeEnrollment.JoinAsync(Client(), new ExchangeJoinRequest
            {
                Host = "nas.example.org", Port = 22022, Pin = new ExchangePin(_server.Leaf, _server.Key),
                Login = "alice", Password = "Passw0rdTest", DeviceName = name,
            }, null, CancellationToken.None);
            Assert.True(joined.Ok, joined.Code);
            return new Device(joined.Value!, new ExchangeNotesSync(Client(), () => { },
                () => new DateTime(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc)));
        }

        /// <summary>One device of the account: its entry, its notes, its sync state - and the hooks a user's edit fires (phase 3).</summary>
        private sealed class Device
        {
            public readonly ExchangeAccountEntry Entry;
            public readonly ExchangeNotesSyncState State = new ExchangeNotesSyncState();
            private readonly ListNotes _local = new ListNotes();
            private readonly ExchangeNotesSync _sync;
            private int _clock;

            public Device(ExchangeAccountEntry entry, ExchangeNotesSync sync) { Entry = entry; _sync = sync; }

            public List<QuickNote> Notes => _local.Items;

            public Task<ExchangeNotesSyncReport> Sync() => _sync.SyncAsync(Entry, _local, State, CancellationToken.None);

            public QuickNote Create(string text, string? title = null)
            {
                DateTime at = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc).AddMinutes(++_clock);
                var note = new QuickNote { Title = title, Kind = QuickNoteKind.Text, RawText = text, CreatedAtUtc = at, UpdatedAtUtc = at };
                _local.Items.Add(note);
                return note.Clone();
            }

            public void Edit(Guid id, string text)
            {
                QuickNote note = _local.Items.Single(n => n.Id == id);
                note.RawText = text;
                note.UpdatedAtUtc = note.UpdatedAtUtc.AddSeconds(++_clock);
                State.MarkChanged(id);
            }

            public void Delete(Guid id)
            {
                _local.Items.RemoveAll(n => n.Id == id);
                State.MarkDeleted(id);
            }
        }

        private sealed class ListNotes : IExchangeNotesLocal
        {
            public readonly List<QuickNote> Items = new List<QuickNote>();

            public IReadOnlyList<QuickNote> Snapshot() => Items.Select(n => n.Clone()).ToList();
            public QuickNote? Find(Guid id) => Items.FirstOrDefault(n => n.Id == id)?.Clone();

            /// <summary>Ids the test declares "being edited right now": the sync must leave them alone.</summary>
            public readonly HashSet<Guid> Editing = new HashSet<Guid>();

            public bool ApplyRemote(QuickNote note, bool restoreDeleted = false)
            {
                if (Editing.Contains(note.Id)) return false;
                int at = Items.FindIndex(n => n.Id == note.Id);
                QuickNote copy = note.Clone();
                if (at < 0) { Items.Add(copy); return true; }
                copy.CreatedAtUtc = Items[at].CreatedAtUtc;
                Items[at] = copy;
                return true;
            }

            public bool DeleteRemote(Guid id, bool evenIfEdited)
            {
                if (!evenIfEdited && Editing.Contains(id)) return false;
                Items.RemoveAll(n => n.Id == id);
                return true;
            }
            public void AddLocal(QuickNote note) => Items.Add(note.Clone());
        }
    }
}
