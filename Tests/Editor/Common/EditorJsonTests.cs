using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using NUnit.Framework;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 에디터 공용 JSON 파서/작성기(EditorJson)의 규칙을 확인합니다.
    /// </summary>
    public sealed class EditorJsonTests
    {
        #region Tests - Parse

        [Test]
        public void Parse_ObjectKeepsKeyOrder()
        {
            EditorJson.JsonObject root = (EditorJson.JsonObject)EditorJson.Parse("{\"b\":1,\"a\":2,\"c\":3}");
            Assert.AreEqual(new[] { "b", "a", "c" }, new[] { root[0].Key, root[1].Key, root[2].Key });
            Assert.AreEqual(2d, root.GetNumber("a"));
            Assert.IsTrue(root.Has("c"));
            Assert.IsFalse(root.Has("d"));
            Assert.IsNull(root.Get("d"));
        }

        [Test]
        public void Parse_NestedValues()
        {
            object parsed = EditorJson.Parse(" { \"frames\" : [ { \"name\": \"idle\", \"loop\": true, \"pivot\": null }, [1, [2]] ], \"meta\": {} } ");
            EditorJson.JsonObject root = (EditorJson.JsonObject)parsed;
            List<object> frames = root.GetArray("frames");
            Assert.AreEqual(2, frames.Count);

            EditorJson.JsonObject first = (EditorJson.JsonObject)frames[0];
            Assert.AreEqual("idle", first.GetString("name"));
            Assert.IsTrue(first.GetBool("loop"));
            Assert.IsTrue(first.Has("pivot"));
            Assert.IsNull(first.Get("pivot"));

            List<object> second = (List<object>)frames[1];
            Assert.AreEqual(1d, second[0]);
            Assert.AreEqual(2d, ((List<object>)second[1])[0]);
            Assert.AreEqual(0, root.GetObject("meta").Count);
        }

        [Test]
        public void Parse_NumbersIgnoreCurrentCulture()
        {
            CultureInfo previous = Thread.CurrentThread.CurrentCulture;
            try
            {
                //== 소수점이 ',' 인 문화권에서도 '.' 로 읽어야 합니다.
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                List<object> values = (List<object>)EditorJson.Parse("[1.5, -2, 3e2, 1.25E-1, 12345678901234]");
                Assert.AreEqual(1.5d, values[0]);
                Assert.AreEqual(-2d, values[1]);
                Assert.AreEqual(300d, values[2]);
                Assert.AreEqual(0.125d, values[3]);
                Assert.AreEqual(12345678901234d, values[4]);
                Assert.AreEqual("[1.5,0.125]", EditorJson.Serialize(new List<object> { 1.5d, 0.125f }));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previous;
            }
        }

        [Test]
        public void Parse_StringEscapes()
        {
            string parsed = (string)EditorJson.Parse("\"a\\\"b\\\\c\\/d\\n\\t\\r\\b\\f\\u00e9\\uD83D\\uDE00\"");
            Assert.AreEqual("a\"b\\c/d\n\t\r\b\fé\U0001F600", parsed);
        }

        [Test]
        public void Parse_MalformedThrowsFormatException()
        {
            Assert.Throws<FormatException>(() => EditorJson.Parse(null));
            Assert.Throws<FormatException>(() => EditorJson.Parse(""));
            Assert.Throws<FormatException>(() => EditorJson.Parse("{\"a\":1"));
            Assert.Throws<FormatException>(() => EditorJson.Parse("[1,2"));
            Assert.Throws<FormatException>(() => EditorJson.Parse("\"open"));
            Assert.Throws<FormatException>(() => EditorJson.Parse("{a:1}"));
            Assert.Throws<FormatException>(() => EditorJson.Parse("[1] x"));
            Assert.Throws<FormatException>(() => EditorJson.Parse("tru"));
            Assert.Throws<FormatException>(() => EditorJson.Parse("1.2.3"));
            Assert.Throws<FormatException>(() => EditorJson.Parse("\"\\u12\""));
        }

        #endregion

        #region Tests - Serialize

        [Test]
        public void Serialize_RoundTrip()
        {
            EditorJson.JsonObject source = new EditorJson.JsonObject();
            source.Set("name", "줄\n\"따옴표\"\\");
            source.Set("count", 3);
            source.Set("ratio", 0.1d);
            source.Set("on", false);
            source.Set("none", null);
            source.Set("list", new List<object> { 1L, "x", new EditorJson.JsonObject() });
            source.Set("count", 4);

            string compact = EditorJson.Serialize(source);
            Assert.AreEqual("{\"name\":\"줄\\n\\\"따옴표\\\"\\\\\",\"count\":4,\"ratio\":0.1,\"on\":false,\"none\":null,\"list\":[1,\"x\",{}]}", compact);

            EditorJson.JsonObject back = (EditorJson.JsonObject)EditorJson.Parse(compact);
            Assert.AreEqual("줄\n\"따옴표\"\\", back.GetString("name"));
            Assert.AreEqual(4d, back.GetNumber("count"));
            Assert.AreEqual(0.1d, back.GetNumber("ratio"));
            Assert.AreEqual(EditorJson.Serialize(back), EditorJson.Serialize(EditorJson.Parse(EditorJson.Serialize(source, true))));
        }

        [Test]
        public void Serialize_Pretty()
        {
            EditorJson.JsonObject source = new EditorJson.JsonObject();
            source.Set("a", new List<object> { 1, 2 });
            source.Set("b", new List<object>());
            Assert.AreEqual("{\n  \"a\": [\n    1,\n    2\n  ],\n  \"b\": []\n}", EditorJson.Serialize(source, true));
        }

        [Test]
        public void Serialize_ControlCharsAndNonFinite()
        {
            Assert.AreEqual("\"\\u0001\"", EditorJson.Serialize("\u0001"));
            Assert.AreEqual("[null,null]", EditorJson.Serialize(new List<object> { double.NaN, double.PositiveInfinity }));
            Assert.Throws<ArgumentException>(() => EditorJson.Serialize(new object()));
        }

        #endregion
    }
}
