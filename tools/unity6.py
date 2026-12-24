# UnityPy 1.25.3 can't read EFT 1.3.5's bundles (serialized file format 23, Unity 6000.5): each type
# has a second 16-byte hash, and its type tree starts with a size, the tag "mhtt" and a version.
# Import this before UnityPy.load. Older files are read as before.
import importlib
S = importlib.import_module('UnityPy.files.SerializedFile')
T = importlib.import_module('UnityPy.helpers.TypeTreeNode').TypeTreeNode
_blob = T.parse_blob.__func__
def parse_blob(cls, reader, version):
    if version >= 23:
        reader.read_bytes(16)
        reader.read_int()
        tag = bytes(reader.read_bytes(4))
        if tag != b'mhtt': raise ValueError(f'type tree tag {tag!r}')
        reader.read_int()
    return _blob(cls, reader, version)
T.parse_blob = classmethod(parse_blob)
