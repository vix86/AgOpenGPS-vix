using System;

namespace AgLibrary
{
    public static class BrickImuMessage
    {
        public const byte Pgn = 0xD5;
        public const byte Source = 0x7C;
        public const int SampleLength = 12;
        public const int DisconnectLength = 6;

        public static byte[] Sample(short heading, short roll, short pitch)
        {
            var packet = new byte[] { 0x80, 0x81, Source, Pgn, 6, 0, 0, 0, 0, 0, 0, 0 };
            BitConverter.GetBytes(heading).CopyTo(packet, 5);
            BitConverter.GetBytes(roll).CopyTo(packet, 7);
            BitConverter.GetBytes(pitch).CopyTo(packet, 9);
            SetChecksum(packet);
            return packet;
        }

        public static byte[] Disconnect()
        {
            var packet = new byte[] { 0x80, 0x81, Source, Pgn, 0, 0 };
            SetChecksum(packet);
            return packet;
        }

        private static void SetChecksum(byte[] packet)
        {
            int sum = 0;
            for (int index = 2; index < packet.Length - 1; index++)
                sum += packet[index];
            packet[packet.Length - 1] = unchecked((byte)sum);
        }
    }
}
