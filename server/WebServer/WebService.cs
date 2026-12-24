using System;
using System.Web.Http.SelfHost;
using System.Web.Http;

namespace RemoteInvoker
{
    class WebService
    {  
        public static void StartWebService()
        {
            /*
             * using the following example:
             * https://www.dotnetcurry.com/aspnet/896/self-host-aspnet-webapi-without-iis
             * use http://localhost/api/Contacts to retrieve xml with contacts
             */

            // Avoid thread-pool ramp-up delay and the default limit of 2 connections per host towards DeepL and Azure
            System.Threading.ThreadPool.SetMinThreads(64, 64);
            System.Net.ServicePointManager.DefaultConnectionLimit = 64;

            Uri baseAddres;

            baseAddres = new Uri("http://localhost:8080");
            //baseAddres = new Uri("https://localhost:443");
            //baseAddres = new Uri("http://localhost:80");

            // Set up server configuration
            HttpSelfHostConfiguration config = new HttpSelfHostConfiguration(baseAddres);
            config.MaxReceivedMessageSize = 2147483647;
            // Required for the kerk-online push stream (otherwise responses are buffered)
            config.TransferMode = System.ServiceModel.TransferMode.StreamedResponse;
            config.SendTimeout = TimeSpan.FromHours(1);
            config.Routes.MapHttpRoute(
              name: "DefaultApi",
              routeTemplate: "api/{controller}/{id}",
              defaults: new { id = RouteParameter.Optional }
            );
            config.MessageHandlers.Add(new RequestHandler());


            // Start with an empty kerk-online text after a server restart
            RequestHandler.ClearKerkOnline();

            // Create server
            var server = new HttpSelfHostServer(config);
            // Start listening
            server.OpenAsync().Wait();
            Console.WriteLine("Web API Self hosted on " + baseAddres);
        }
    }
}
