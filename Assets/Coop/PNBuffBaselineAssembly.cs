using System;
using System.IO;
using System.Collections.Generic;

namespace ProjectN.Coop
{
    public sealed class PNBuffBaselineAssembly:IDisposable
    {
        public PNBuffPacket Header {get;}
        private readonly byte[] bytes;
        private IDisposable reservation;
        private readonly Func<int,IDisposable> reserveStructure;
        private readonly List<IDisposable> structures=new List<IDisposable>();
        private int next,position;
        public double Started {get;}
        public bool Complete=>next==Header.Count;
        public PNBuffBaselineAssembly(PNBuffPacket first,double now,Func<int,IDisposable> reserve,Func<int,IDisposable> reserveStructure=null)
        {
            PNBuffWire.ValidatePacket(first);if(first.Index!=0)throw new FormatException("Buff transfer must begin at fragment zero.");
            Header=first;Started=now;this.reserveStructure=reserveStructure;
            // EN: The bytes three times (fragments, whole body, what is read out of it) plus 64 for every entry the body can hold. Its size says how many that is at most, so
            // a crowd of small states costs what it weighs. The largest possible count was charged before, 256 KB for a state of 60 bytes: 32 bodies filled the budget and the guest was dropped.
            // VI: Giữ chỗ theo cỡ thật của bản trạng thái, không theo số mục tối đa.
            reservation=reserve(checked(first.Total*3+PNBuffWire.EntriesAtMost(first.Total,first.Kind==0?4096:256)*64));
            try{bytes=new byte[first.Total];Add(first);}catch{reservation.Dispose();reservation=null;throw;}
        }
        public void Add(PNBuffPacket p)
        {
            PNBuffWire.ValidatePacket(p);var h=Header;
            if(!p.Stream.Equals(h.Stream)||p.Transfer!=h.Transfer||p.Kind!=h.Kind||p.Revision!=h.Revision||p.Time!=h.Time||p.HostTime!=h.HostTime||p.Rate!=h.Rate||p.ClockRevision!=h.ClockRevision||p.ClockStamp!=h.ClockStamp||p.ClockTime!=h.ClockTime||p.ClockBaseline!=h.ClockBaseline||p.Total!=h.Total||p.Count!=h.Count||p.Index!=next)throw new FormatException("Conflicting/out-of-order Buff transfer.");
            Buffer.BlockCopy(p.Body,0,bytes,position,p.Body.Length);position+=p.Body.Length;next++;
        }
        public byte[] Body(){if(!Complete||position!=bytes.Length)throw new InvalidDataException("Incomplete Buff transfer.");return bytes;}
        public void ReserveNodes(int count){if(reserveStructure!=null)structures.Add(reserveStructure(checked(count*128)));}
        public void Dispose(){foreach(var lease in structures)lease.Dispose();structures.Clear();reservation?.Dispose();reservation=null;}
    }
}
