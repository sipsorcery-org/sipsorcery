//-----------------------------------------------------------------------------
// Filename: aom_thread.cs
//
// Description: Port of:
//  - aom_util/aom_thread.h
//  - aom_util/aom_thread.c
// libaom commit d03d2c63a.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libaom LICENSE (BSD 2-Clause) and PATENTS
// files, reproduced in LIBAOM_LICENSE and LIBAOM_PATENTS.
//-----------------------------------------------------------------------------

/*
 * Copyright (c) 2016, Alliance for Open Media. All rights reserved.
 *
 * This source code is subject to the terms of the BSD 2 Clause License and
 * the Alliance for Open Media Patent License 1.0. If the BSD 2 Clause License
 * was not distributed with this source code in the LICENSE file, you can
 * obtain it at www.aomedia.org/license/software. If the Alliance for Open
 * Media Patent License 1.0 was not distributed with this source code in the
 * PATENTS file, you can obtain it at www.aomedia.org/license/patent.
 */

#nullable disable

namespace SIPSorcery.AV1;

internal static unsafe partial class aom_thread
{
    // ---- aom_thread.h ----
    //
    // Multi-threaded worker
    //
    // Original source:
    //  https://chromium.googlesource.com/webm/libwebp

    // State of the worker thread object
    // enum AVxWorkerStatus
    internal const int AVX_WORKER_STATUS_NOT_OK = 0;
    internal const int AVX_WORKER_STATUS_OK = 1;
    internal const int AVX_WORKER_STATUS_WORKING = 2;

    // Function to be called by the worker thread. Takes two opaque pointers as
    // arguments (data1 and data2). Should return true on success and return false
    // in case of error.

    // Platform-dependent implementation details for the worker.



    // Install a new set of threading functions, overriding the defaults. This
    // should be done before any workers are started, i.e., before any encoding or
    // decoding takes place. The contents of the interface struct are copied, it
    // is safe to free the corresponding memory after this call. This function is
    // not thread-safe. Return false in case of invalid pointer or methods.

    // Retrieve the currently set thread worker interface.

    //------------------------------------------------------------------------------

    // ---- aom_thread.c ----
    //
    // Multi-threaded worker
    //
    // Original source:
    //  https://chromium.googlesource.com/webm/libwebp

    // Enable GNU extensions in glibc so that we can call pthread_setname_np().
    // This must be before any #include statements.


    //------------------------------------------------------------------------------

    // Forward declaration.

    private static void* thread_loop(void* ptr)
    {
  AVxWorker* worker = (AVxWorker *)ptr;
  pthread_mutex_lock(&worker->impl_->mutex_);
  for (;;) {
    while (worker->status_ == AVX_WORKER_STATUS_OK) {  // wait in idling mode
      pthread_cond_wait(&worker->impl_->condition_, &worker->impl_->mutex_);
    }
    if (worker->status_ == AVX_WORKER_STATUS_WORKING) {
      // When worker->status_ is AVX_WORKER_STATUS_WORKING, the main thread
      // doesn't change worker->status_ and will wait until the worker changes
      // worker->status_ to AVX_WORKER_STATUS_OK. See change_state(). So the
      // worker can safely call execute() without holding worker->impl_->mutex_.
      // When the worker reacquires worker->impl_->mutex_, worker->status_ must
      // still be AVX_WORKER_STATUS_WORKING.
      pthread_mutex_unlock(&worker->impl_->mutex_);
      execute(worker);
      pthread_mutex_lock(&worker->impl_->mutex_);
      Debug.Assert(worker->status_ == AVX_WORKER_STATUS_WORKING);
      worker->status_ = AVX_WORKER_STATUS_OK;
      // signal to the main thread that we're done (for sync())
      pthread_cond_signal(&worker->impl_->condition_);
    } else {
      Debug.Assert(worker->status_ == AVX_WORKER_STATUS_NOT_OK);  // finish the worker
      break;
    }
  }
  pthread_mutex_unlock(&worker->impl_->mutex_);
  return null;  // Thread is finished
}

    // main thread state control
    private static void change_state(AVxWorker* worker, AVxWorkerStatus new_status)
    {
  // No-op when attempting to change state on a thread that didn't come up.
  // Checking status_ without acquiring the lock first would result in a data
  // race.
  if (worker->impl_ == null) return;

  pthread_mutex_lock(&worker->impl_->mutex_);
  if (worker->status_ >= AVX_WORKER_STATUS_OK) {
    // wait for the worker to finish
    while (worker->status_ != AVX_WORKER_STATUS_OK) {
      pthread_cond_wait(&worker->impl_->condition_, &worker->impl_->mutex_);
    }
    // assign new status and release the working thread if needed
    if (new_status != AVX_WORKER_STATUS_OK) {
      worker->status_ = new_status;
      pthread_cond_signal(&worker->impl_->condition_);
    }
  }
  pthread_mutex_unlock(&worker->impl_->mutex_);
}

    //------------------------------------------------------------------------------

    private static void init(AVxWorker* worker)
    {
  memset(worker, 0, sizeof(AVxWorker));
  worker->status_ = AVX_WORKER_STATUS_NOT_OK;
}

    private static int sync(AVxWorker* worker)
    {
  change_state(worker, AVX_WORKER_STATUS_OK);
  Debug.Assert(worker->status_ <= AVX_WORKER_STATUS_OK);
  return (((worker->had_error) == 0) ? 1 : 0);
}

    private static int reset(AVxWorker* worker)
    {
  int ok = 1;
  worker->had_error = 0;
  if (worker->status_ < AVX_WORKER_STATUS_OK) {
    worker->impl_ = (AVxWorkerImpl *)aom_calloc(1, sizeof(AVxWorkerImpl));
    if (worker->impl_ == null) {
      return 0;
    }
    pthread_mutex_init(&worker->impl_->mutex_, null);
    pthread_cond_init(&worker->impl_->condition_, null);
    pthread_mutex_lock(&worker->impl_->mutex_);
    ok = (((pthread_create(&worker->impl_->thread_, null, &thread_loop, worker)) == 0) ? 1 : 0);
    if (ok != 0) worker->status_ = AVX_WORKER_STATUS_OK;
    pthread_mutex_unlock(&worker->impl_->mutex_);
    if (ok == 0) {
      pthread_mutex_destroy(&worker->impl_->mutex_);
      pthread_cond_destroy(&worker->impl_->condition_);
      aom_free(worker->impl_);
      worker->impl_ = null;
      return 0;
    }
  } else if (worker->status_ > AVX_WORKER_STATUS_OK) {
    ok = sync(worker);
  }
  Debug.Assert((ok == 0) || (worker->status_ == AVX_WORKER_STATUS_OK));
  return ok;
}

    private static void execute(AVxWorker* worker)
    {
  if (worker->hook != null) {
    worker->had_error |= (((worker->hook(worker->data1, worker->data2)) == 0) ? 1 : 0);
  }
}

    private static void launch(AVxWorker* worker)
    {
  change_state(worker, AVX_WORKER_STATUS_WORKING);
}

    private static void end(AVxWorker* worker)
    {
  if (worker->impl_ != null) {
    change_state(worker, AVX_WORKER_STATUS_NOT_OK);
    pthread_join(worker->impl_->thread_, null);
    pthread_mutex_destroy(&worker->impl_->mutex_);
    pthread_cond_destroy(&worker->impl_->condition_);
    aom_free(worker->impl_);
    worker->impl_ = null;
  }
  Debug.Assert(worker->status_ == AVX_WORKER_STATUS_NOT_OK);
}

    //------------------------------------------------------------------------------

    private static AVxWorkerInterface g_worker_interface = new AVxWorkerInterface { init = &init, reset = &reset, sync = &sync, launch = &launch, execute = &execute, end = &end };

    internal static int aom_set_worker_interface(AVxWorkerInterface* winterface)
    {
  if (winterface == null || winterface->init == null ||
      winterface->reset == null || winterface->sync == null ||
      winterface->launch == null || winterface->execute == null ||
      winterface->end == null) {
    return 0;
  }
  g_worker_interface = *winterface;
  return 1;
}

    internal static AVxWorkerInterface* aom_get_worker_interface()
    {
  return addr(ref g_worker_interface);
}

    //------------------------------------------------------------------------------
}

// Synchronization object used to launch job in the worker thread
internal unsafe struct AVxWorker
{
    public AVxWorkerImpl* impl_;
    public AVxWorkerStatus status_;
    public byte* thread_name;
    public AVxWorkerHook hook;
    public void* data1;
    public void* data2;
    public int had_error;
}

// The interface for all thread-worker related functions. All these functions
// must be implemented.
internal unsafe struct AVxWorkerInterface
{
    public delegate*<SIPSorcery.AV1.AVxWorker*, void> init;
    public delegate*<SIPSorcery.AV1.AVxWorker*, int> reset;
    public delegate*<SIPSorcery.AV1.AVxWorker*, int> sync;
    public delegate*<SIPSorcery.AV1.AVxWorker*, void> launch;
    public delegate*<SIPSorcery.AV1.AVxWorker*, void> execute;
    public delegate*<SIPSorcery.AV1.AVxWorker*, void> end;
}

internal unsafe struct AVxWorkerImpl
{
    public pthread_mutex_t mutex_;
    public pthread_cond_t condition_;
    public pthread_t thread_;
}
