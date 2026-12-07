using System.Drawing;
using System.Reflection;
using System.Resources;
using Newtonsoft.Json;

namespace ClassicWpf.Helpers
{
    /// <summary>Greeting text and resources; uses a package (Newtonsoft.Json) and a resx resource.</summary>
    public static class Greeting
    {
        /// <summary>Returns the text as a JSON string.</summary>
        /// <param name="text">The text to wrap.</param>
        /// <returns>The JSON representation of <paramref name="text"/>.</returns>
        public static string AsJson(string text)
        {
            return JsonConvert.SerializeObject(text);
        }

        /// <summary>Loads the PNG that Resources.resx embeds.</summary>
        /// <returns>The bitmap named Pixel.</returns>
        public static Bitmap LoadPixel()
        {
            var resources = new ResourceManager("ClassicWpf.Resources", Assembly.GetExecutingAssembly());
            return (Bitmap)resources.GetObject("Pixel");
        }
    }
}
