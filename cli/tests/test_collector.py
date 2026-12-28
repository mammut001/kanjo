import gc
import unittest
from unittest import mock

from kanjo import cli


class CollectorTest(unittest.TestCase):
    def run_main(self, func, argv):
        with mock.patch.object(cli, "build_parser") as parser:
            parser.return_value.parse_args.return_value = mock.Mock(func=func, command=argv)
            return cli.main([argv])

    def test_off_during_an_export_and_back_on_afterwards(self):
        seen = []
        self.assertEqual(self.run_main(lambda args: seen.append(gc.isenabled()) or 0, "export"), 0)
        self.assertEqual(seen, [False])
        self.assertTrue(gc.isenabled())

    def test_back_on_after_a_failure(self):
        def fail(args):
            raise RuntimeError("x")
        with self.assertRaises(RuntimeError):
            self.run_main(fail, "export")
        self.assertTrue(gc.isenabled())

    def test_stays_on_in_the_terminal_ui(self):
        seen = []
        self.run_main(lambda args: seen.append(gc.isenabled()) or 0, "usage")
        self.assertEqual(seen, [True])


if __name__ == "__main__":
    unittest.main()
