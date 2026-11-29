//-----------------------------------------------------------------------------
// Filename: vpx_thread.cs
//
// Description: Port of:
//  - vpx_util/vpx_thread.h
//  - vpx_util/vpx_thread.c
// libvpx commit d1186e5b1.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libvpx LICENSE (BSD 3-Clause) and PATENTS
// files, reproduced in LIBVPX_LICENSE and LIBVPX_PATENTS.
//-----------------------------------------------------------------------------

/*
 *  Copyright (c) 2010 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vpx_thread
{
    // ---- vpx_thread.h ----
    // Copyright 2013 Google Inc. All Rights Reserved.
    //
    // Use of this source code is governed by a BSD-style license
    // that can be found in the COPYING file in the root of the source
    // tree. An additional intellectual property rights grant can be found
    // in the file PATENTS. All contributing project authors may
    // be found in the AUTHORS file in the root of the source tree.
    // -----------------------------------------------------------------------------
    //
    // Multi-threaded worker
    //
    // Original source:
    //  https://chromium.googlesource.com/webm/libwebp

    // State of the worker thread object
    // enum VPxWorkerStatus
    internal const int VPX_WORKER_STATUS_NOT_OK = 0;
    internal const int VPX_WORKER_STATUS_OK = 1;
    internal const int VPX_WORKER_STATUS_WORKING = 2;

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

    // ---- vpx_thread.c ----
    // Copyright 2013 Google Inc. All Rights Reserved.
    //
    // Use of this source code is governed by a BSD-style license
    // that can be found in the COPYING file in the root of the source
    // tree. An additional intellectual property rights grant can be found
    // in the file PATENTS. All contributing project authors may
    // be found in the AUTHORS file in the root of the source tree.
    // -----------------------------------------------------------------------------
    //
    // Multi-threaded worker
    //
    // Original source:
    //  https://chromium.googlesource.com/webm/libwebp

    // Enable GNU extensions in glibc so that we can call pthread_setname_np().
    // This must be before any #include statements.

    //------------------------------------------------------------------------------

    private static void init(VPxWorker* worker)
    {
  memset(worker, 0, sizeof(VPxWorker));
  worker->status_ = VPX_WORKER_STATUS_NOT_OK;
}

    private static int sync(VPxWorker* worker)
    {
  Debug.Assert(worker->status_ <= VPX_WORKER_STATUS_OK);
  return (((worker->had_error) == 0) ? 1 : 0);
}

    private static int reset(VPxWorker* worker)
    {
  int ok = 1;
  worker->had_error = 0;
  if (worker->status_ < VPX_WORKER_STATUS_OK) {
    worker->status_ = VPX_WORKER_STATUS_OK;
  } else if (worker->status_ > VPX_WORKER_STATUS_OK) {
    ok = sync(worker);
  }
  Debug.Assert((ok == 0) || (worker->status_ == VPX_WORKER_STATUS_OK));
  return ok;
}

    private static void execute(VPxWorker* worker)
    {
  if (worker->hook != null) {
    worker->had_error |= (((worker->hook(worker->data1, worker->data2)) == 0) ? 1 : 0);
  }
}

    private static void launch(VPxWorker* worker)
    {
  execute(worker);
}

    private static void end(VPxWorker* worker)
    {
  worker->status_ = VPX_WORKER_STATUS_NOT_OK;
  Debug.Assert(worker->impl_ == null);
  Debug.Assert(worker->status_ == VPX_WORKER_STATUS_NOT_OK);
}

    //------------------------------------------------------------------------------

    private static readonly VPxWorkerInterface* g_worker_interface_p = make_worker_interface();

    // The CONFIG_MULTITHREAD 0 interface above runs every job on the calling
    // thread; worker_threads.make_interface() threads the lock-free hooks.
    private static VPxWorkerInterface* make_worker_interface()
    {
        VPxWorkerInterface* p = Tab.Zeroed<VPxWorkerInterface>(1);
        *p = worker_threads.make_interface();
        return p;
    }

    internal static int vpx_set_worker_interface(VPxWorkerInterface* winterface)
    {
  if (winterface == null || winterface->init == null ||
      winterface->reset == null || winterface->sync == null ||
      winterface->launch == null || winterface->execute == null ||
      winterface->end == null) {
    return 0;
  }
  *g_worker_interface_p = *winterface;
  return 1;
}

    internal static VPxWorkerInterface* vpx_get_worker_interface()
    {
  return g_worker_interface_p;
}

    //------------------------------------------------------------------------------
}

// Synchronization object used to launch job in the worker thread
internal unsafe struct VPxWorker
{
    public VPxWorkerImpl* impl_;
    public VPxWorkerStatus status_;
    public byte* thread_name;
    public VPxWorkerHook hook;
    public void* data1;
    public void* data2;
    public int had_error;
}

// The interface for all thread-worker related functions. All these functions
// must be implemented.
internal unsafe struct VPxWorkerInterface
{
    public delegate*<SIPSorcery.VP9.VPxWorker*, void> init;
    public delegate*<SIPSorcery.VP9.VPxWorker*, int> reset;
    public delegate*<SIPSorcery.VP9.VPxWorker*, int> sync;
    public delegate*<SIPSorcery.VP9.VPxWorker*, void> launch;
    public delegate*<SIPSorcery.VP9.VPxWorker*, void> execute;
    public delegate*<SIPSorcery.VP9.VPxWorker*, void> end;
}

// C: struct VPxWorkerImpl is only defined in the multi-threaded build. The
// port's worker_threads (vpx_ports/worker_threads.cs) keeps a GCHandle to the
// worker's thread in impl_ instead, and never dereferences it as this struct.
internal struct VPxWorkerImpl
{
}
