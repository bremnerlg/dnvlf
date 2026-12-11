#!/usr/bin/env python3
"""Writes a .licenses resource as the .NET Framework license compiler (lc.exe) does: a BinaryFormatter
(NRBF) payload of object[] { crypto key, Hashtable { type's assembly-qualified name -> licence key } }.

usage: make-licenses.py <output> <crypto key> <type name> <licence key>
"""
import struct
import sys


def text(value):
    """A LengthPrefixedString: 7-bit encoded length, then UTF-8."""
    data = value.encode("utf-8")
    length, prefix = len(data), bytearray()
    while True:
        byte = length & 0x7F
        length >>= 7
        prefix.append(byte | (0x80 if length else 0))
        if not length:
            return bytes(prefix) + data


def string_record(object_id, value):
    """BinaryObjectString."""
    return b"\x06" + struct.pack("<i", object_id) + text(value)


def main():
    output, crypto_key, type_name, licence_key = sys.argv[1:5]
    members = ["LoadFactor", "Version", "Comparer", "HashCodeProvider", "HashSize", "Keys", "Values"]
    payload = b"\x00" + struct.pack("<iiii", 1, -1, 1, 0)                  # SerializationHeader
    payload += b"\x10" + struct.pack("<ii", 1, 2)                           # ArraySingleObject: object[2]
    payload += string_record(2, crypto_key)
    payload += b"\x04" + struct.pack("<i", 3) + text("System.Collections.Hashtable") + struct.pack("<i", len(members))
    payload += b"".join(text(name) for name in members)
    payload += bytes([0, 0, 3, 3, 0, 5, 5])                                 # Primitive, Primitive, SystemClass x2, Primitive, ObjectArray x2
    payload += bytes([11, 8]) + text("System.Collections.IComparer") + text("System.Collections.IHashCodeProvider") + bytes([8])
    payload += struct.pack("<fi", 0.72, 2) + b"\x0a\x0a" + struct.pack("<i", 3)   # LoadFactor, Version, two nulls, HashSize
    payload += b"\x09" + struct.pack("<i", 4) + b"\x09" + struct.pack("<i", 5)    # Keys, Values: references
    payload += b"\x10" + struct.pack("<ii", 4, 1) + string_record(6, type_name)
    payload += b"\x10" + struct.pack("<ii", 5, 1) + string_record(7, licence_key)
    payload += b"\x0b"                                                      # MessageEnd
    with open(output, "wb") as stream:
        stream.write(payload)


if __name__ == "__main__":
    main()
