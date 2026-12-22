/*
 * Copyright @ 2015 Atlassian Pty Ltd
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */
/*
 * G.729 is now patent free. See:
 * <a href="http://www.sipro.com">SIPRO Lab Telecom</a>.
 */
/* ITU-T G.729 Software Package Release 2 (November 2006) */
/*
 * ITU-T G.729 Annex C - Reference C code for floating point
 * implementation of G.729
 * Version 1.01 of 15.September.98
*/
/*
----------------------------------------------------------------------
            COPYRIGHT NOTICE
----------------------------------------------------------------------
ITU-T G.729 Annex C ANSI C source code
Copyright (C) 1998, AT&T, France Telecom, NTT, University of
Sherbrooke.  All rights reserved.

----------------------------------------------------------------------
*/
/**
 * Main program of the G.729  8.0 kbit/s decoder.
 *
 * @author Lubomir Marinov (translation of ITU-T C source code to Java)
 */
/*
 * Converted to C# for GroovyG7xx, see https://github.com/jongoochgithub/GroovyCodecs
 */

using System;
using System.Buffers.Binary;
using System.Numerics;
using SIPSorcery.Media.G729Codec;

namespace SIPSorcery.Media
{
    public class G729Decoder : Ld8k
    {
        private static readonly int PACKET_BYTES = L_FRAME / 8;

        /**
         * Synthesis parameters + BFI
         */
        private readonly float[] Az_dec = new float[2 * MP1];

        /**
         * DecLd8k reference
         */
        private readonly DecLd8k decLd8k = new DecLd8k();

        /**
         * Synthesis parameters + BFI
         */
        private readonly int[] parm = new int[PRM_SIZE + 1];

        /**
         * Postfil reference
         */
        private readonly Postfil postfil = new Postfil();

        /**
         * PostPro reference
         */
        private readonly PostPro postPro = new PostPro();

        /**
         *  postfilter output
         */
        private readonly float[] pst_out = new float[L_FRAME];

        /**
         * Synthesis
         */
        private readonly float[] synth;

        /**
         * Synthesis
         */
        private readonly float[] synth_buf = new float[L_FRAME + M];

        /**
         * Synthesis
         */
        private readonly int synth_offset;

        /**
         * voicing for previous subframe
         */
        private int voicing;

        /**
         * Initialization of decoder
         */

        public G729Decoder()
        {

            synth = synth_buf;
            synth_offset = M;

            decLd8k.init_decod_ld8k();
            postfil.init_post_filter();
            postPro.init_post_process();

            voicing = 60;
        }

        /**
         * Converts floats array into shorts array.
         *
         * @param floats
         * @param shorts
         */
        private static void floats2shorts(float[] floats, Span<short> shorts)
        {
            var i = 0;
            if (Vector.IsHardwareAccelerated)
            {
                // The same steps in every lane: adding -0.5 is subtracting 0.5, the clamps keep the value in
                // range, and the conversion truncates as the cast does.
                var width = Vector<float>.Count;
                var half = new Vector<float>(0.5f);
                var minusHalf = new Vector<float>(-0.5f);
                var max = new Vector<float>(32767.0f);
                var min = new Vector<float>(-32768.0f);
                var input = floats.AsSpan();
                for (; i <= input.Length - 2 * width; i += 2 * width)
                {
                    var f0 = Lanes.load(input, i);
                    var f1 = Lanes.load(input, i + width);
                    f0 += Vector.ConditionalSelect(Vector.GreaterThanOrEqual(f0, Vector<float>.Zero), half, minusHalf);
                    f1 += Vector.ConditionalSelect(Vector.GreaterThanOrEqual(f1, Vector<float>.Zero), half, minusHalf);
                    f0 = Vector.Max(Vector.Min(f0, max), min);
                    f1 = Vector.Max(Vector.Min(f1, max), min);
                    Lanes.store(shorts, i, Vector.Narrow(Vector.ConvertToInt32(f0), Vector.ConvertToInt32(f1)));
                }
            }
            for (; i < floats.Length; i++)
            {
                /* round and convert to int */
                var f = floats[i];
                if (f >= 0.0f)
                    f += 0.5f;
                else
                    f -= 0.5f;
                if (f > 32767.0f)
                    f = 32767.0f;
                if (f < -32768.0f)
                    f = -32768.0f;
                shorts[i] = (short)f;
            }
        }

        /// <summary>
        /// The parameters of one packet, read straight from its 80 bits, most significant first, as
        /// bits2prm_ld8k reads them from the ITU serial words; parm[0] = 0, the frame is not erased.
        /// </summary>
        private void unpack(ReadOnlySpan<byte> packet)
        {
            // The packet's 80 bits, most significant first: bits 0-63 in hi, 64-79 at the top of lo.
            var hi = BinaryPrimitives.ReadUInt64BigEndian(packet);
            var lo = (ulong)BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(8)) << 48;
            var bitsno = TabLd8k.bitsno;
            var bit = 0;
            parm[0] = 0;
            for (var i = 0; i < PRM_SIZE; i++)
            {
                // The 64 bits from this field's first one on; the field is at their top.
                var window = bit == 0 ? hi : bit < 64 ? hi << bit | lo >> (64 - bit) : lo << (bit - 64);
                var n = bitsno[i];
                parm[i + 1] = (int)(window >> (64 - n));
                bit += n;
            }
        }

        /**
         * Process <code>SERIAL_SIZE</code> short of speech.
         *
         * @param sp16      output : speech short array
         */
        private void ProcessPacket(Span<short> sp16)
        {
            /* parm[] holds the parameters, parm[0] = 1 if the frame is erased (unpack, Conceal) */

            /* check parity and put 1 in parm[4] if parity error */

            parm[4] = PParity.check_parity_pitch(parm[3], parm[4]);

            var t0_first = decLd8k.decod_ld8k(parm, voicing, synth, synth_offset, Az_dec); /* Decoder */

            /* Post-filter and decision on voicing parameter */
            voicing = 0;

            // The reference synthesises both subframes, then post-filters each. Its recursive filters are
            // run here in that order for each chain, but those that do not wait for each other run
            // together (Filter.syn_filt with several), each to the bit as on its own:
            // synthesis of subframe 0, with the post-filter's impulse responses of both subframes;
            // synthesis of subframe 1, with the post-filter's 1/A(gamma1) filtering of subframe 0;
            // the 1/A(gamma1) filtering of subframe 1.
            Filter.syn_filt(decLd8k.synthesis(0, Az_dec, synth, synth_offset), postfil.prepare(0, Az_dec, 0),
                postfil.prepare(1, Az_dec, MP1), L_SUBFR);

            int sf_voic = postfil.post_before(0, t0_first, synth, synth_offset); /* voicing for subframe */
            if (sf_voic != 0)
                voicing = sf_voic;
            Filter.syn_filt(decLd8k.synthesis(1, Az_dec, synth, synth_offset), postfil.post_filter(0), L_SUBFR);
            postfil.post_after(synth, synth_offset, pst_out, 0);

            sf_voic = postfil.post_before(1, t0_first, synth, synth_offset + L_SUBFR);
            if (sf_voic != 0)
                voicing = sf_voic;
            // The high-pass post-processing of subframe 0 and subframe 1's 1/A(gamma1) filtering are two
            // chains that wait on their own last outputs: a sample of each in the same loop, the processor
            // runs them side by side. Each still sees its samples in order.
            var highPass = postPro.high_pass(pst_out, 0);
            postfil.post_filter(1).Run(L_SUBFR, ref highPass);
            postPro.save(highPass);
            postfil.post_after(synth, synth_offset + L_SUBFR, pst_out, L_SUBFR);

            Util.copy(synth_buf, L_FRAME, synth_buf, M);

            postPro.post_process(pst_out, L_SUBFR, L_SUBFR);

            floats2shorts(pst_out, sp16);
        }

        /**
         * Main decoder routine
         * Usage :Decoder bitstream_file  outputspeech_file
         *
         * Format for bitstream_file:
         * One (2-byte) synchronization word
         *   One (2-byte) size word,
         *   80 words (2-byte) containing 80 bits.
         *
         * Format for outputspeech_file:
         *   Synthesis is written to a binary file of 16 bits data.
         *
         * @param args bitstream_file  outputspeech_file
         * @throws java.io.IOException
         */
        public byte[] Process(byte[] source)
        {
            var speech = Decode(source);
            var output = new byte[speech.Length * sizeof(short)];
            Buffer.BlockCopy(speech, 0, output, 0, output.Length);
            return output;
        }

        /// <summary>
        /// Makes up the audio of lost 10 ms frames with the decoder's own frame erasure
        /// concealment (ITU-T G.729 section 4.4): it carries on from the last good frame's pitch
        /// and gains, fading, and keeps the decoder's state in step for the frames after.
        /// </summary>
        /// <param name="output">Where to put the audio: a whole number of 10 ms frames (80 samples).</param>
        internal void Conceal(Span<short> output)
        {
            if (output.Length % L_FRAME != 0)
            {
                throw new ArgumentException($"G.729 conceals whole {L_FRAME} sample frames.", nameof(output));
            }

            for (int i = 0; i < output.Length; i += L_FRAME)
            {
                // What the ITU decoder reads from a frame whose serial words hold no bits: an erased frame, every parameter 0.
                Array.Clear(parm, 0, parm.Length);
                parm[0] = 1;
                ProcessPacket(output.Slice(i, L_FRAME));
            }
        }

        internal short[] Decode(byte[] source)
        {
            var speech = new short[source.Length / PACKET_BYTES * L_FRAME];
            var written = Decode(source, speech);
            return written == speech.Length ? speech : speech.AsSpan(0, written).ToArray();
        }

        /// <summary>The samples that a packet of this many bytes decodes to: 80 for each whole 10 byte frame.</summary>
        internal static int DecodedSamples(int bytes) => bytes / PACKET_BYTES * L_FRAME;

        /// <summary>Decodes the whole frames of a packet into speech, which has room for them.</summary>
        /// <returns>The samples written: fewer than the frames hold if a frame fails to decode.</returns>
        internal int Decode(ReadOnlySpan<byte> source, Span<short> speech)
        {
            var written = 0;

            /*-----------------------------------------------------------------*
             *            Loop for each "L_FRAME" speech data                  *
             *-----------------------------------------------------------------*/

            try
            {
                // Iterate over each frame 
                for (var i = 0; i <= source.Length - PACKET_BYTES /* must have a complete frame left */; i += PACKET_BYTES)
                {
                    unpack(source.Slice(i, PACKET_BYTES));
                    ProcessPacket(speech.Slice(written, L_FRAME));
                    written += L_FRAME;
                }
            }
            catch (Exception)
            {
                // No logging as we could get huge log files if any issues arises decoding
            }

            return written;
        }
    }
}